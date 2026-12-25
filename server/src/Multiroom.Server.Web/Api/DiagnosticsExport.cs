using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Multiroom.Server.Playback.Core;
using Multiroom.Server.Web.Gui;

namespace Multiroom.Server.Web.Api;

// ConfigPath is null when the server runs on defaults. Logs are the files the
// GUI's log page tails: this server's own and gui.logs (the core's).
public sealed record DiagnosticsOptions(string? ConfigPath, string DataDirectory, string ServerVersion,
    IReadOnlyList<GuiLog> Logs);

// What a bug report needs, as a zip: manifest.json (versions, the machine and
// what could not be had), logs/ (each with its rotated .1), config/ (the
// server's config and state files), the live views ApiEndpoint.Diagnostics
// hands over, and for every client on the network its log and its own answers
// (clients/<id>/), asked on its control port as ClientUpdates does.
//
// It is made to be sent to someone else: no credential store goes in, and the
// config's secrets are blanked (Redact). Whatever fails is a line in the
// manifest's problems, never the end of the export: it is wanted most when
// something is broken.
public sealed partial class DiagnosticsExport(DiagnosticsOptions options) : IDisposable
{
    // Of each log file, its end.
    private const long MaxLogBytes = 20 * 1024 * 1024;
    private const long MaxClientAnswerBytes = 4 * 1024 * 1024;
    private const string Removed = "(removed)";

    // For all a client is asked; the clients are asked at the same time.
    private static readonly TimeSpan ClientPatience = TimeSpan.FromSeconds(20);

    // Read only, each of them.
    private static readonly string[] ClientCommands =
    [
        "status", "diagnostics", "audioDevices", "inputs", "getServer", "getNetwork", "getCpu", "getDac",
        "getAudioProfile", "getBluetooth", "getLeds", "getPower", "getUpdate",
    ];

    private static readonly string[] StateFiles =
        ["core.json", "logging.json", "playback.json", "playback-positions.json"];

    private static readonly JsonSerializerOptions Json = new(ApiJson.Options) { WriteIndented = true };

    private readonly HttpClient _clients = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(3),
    })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = MaxClientAnswerBytes,
    };

    public void Dispose() => _clients.Dispose();

    // Live: entry path to its view; clients: those the core hears. Problems
    // starts with what the caller could not get.
    public async Task<byte[]> CreateAsync(IReadOnlyDictionary<string, byte[]> live,
        IReadOnlyList<DiscoveredClient> clients, IEnumerable<string> problems, CancellationToken ct)
    {
        var failed = new ConcurrentQueue<string>(problems);
        // Their ids come from beacons: a file name of our own making, one each.
        var asked = await Task.WhenAll(clients.Select((c, i) => AskAsync(c, $"clients/{i + 1:D2}-{FileName(c.Client)}/",
            failed, ct))).ConfigureAwait(false);

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var log in options.Logs)
            {
                AddLog(zip, $"logs/{FileName(log.Name)}.log", log.Path, failed);
                if (File.Exists(log.Path + ".1"))
                    AddLog(zip, $"logs/{FileName(log.Name)}.log.1", log.Path + ".1", failed);
            }
            if (options.ConfigPath is { } config)
                AddJsonFile(zip, "config/server.json", config, failed);
            foreach (var name in StateFiles)
            {
                var path = Path.Combine(options.DataDirectory, name);
                if (File.Exists(path))
                    AddJsonFile(zip, $"config/data/{name}", path, failed);
            }
            foreach (var (path, bytes) in live.Concat(asked.SelectMany(a => a)))
                Add(zip, path, bytes);
            Add(zip, "manifest.json", JsonSerializer.SerializeToUtf8Bytes(new
            {
                created = DateTimeOffset.Now,
                serverVersion = options.ServerVersion,
                os = RuntimeInformation.OSDescription,
                architecture = RuntimeInformation.OSArchitecture.ToString(),
                runtime = RuntimeInformation.FrameworkDescription,
                timeZone = TimeZoneInfo.Local.Id,
                configPath = options.ConfigPath,
                dataDirectory = options.DataDirectory,
                logs = options.Logs,
                problems = failed,
            }, Json));
        }
        return buffer.ToArray();
    }

    internal static byte[] Serialize(object value) => JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), Json);

    // --- a client ------------------------------------------------------------

    private async Task<Dictionary<string, byte[]>> AskAsync(DiscoveredClient client, string directory,
        ConcurrentQueue<string> problems, CancellationToken ct)
    {
        var entries = new Dictionary<string, byte[]> { [directory + "beacon.json"] = Serialize(client) };
        if (!client.Present)
        {
            problems.Enqueue($"client {client.Client}: no recent beacon, not asked");
            return entries;
        }
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(ClientPatience);
        var answers = new JsonObject();
        try
        {
            // The log first: worth the most.
            using (var response = await _clients.GetAsync(UriOf(client, "/api/log"), patience.Token).ConfigureAwait(false))
            {
                if (response.IsSuccessStatusCode)
                    entries[directory + "client.log"] = await response.Content.ReadAsByteArrayAsync(patience.Token).ConfigureAwait(false);
                else
                    problems.Enqueue($"client {client.Client}: no log ({(int)response.StatusCode}: it writes none, or is older than GET /api/log)");
            }
            foreach (var command in ClientCommands)
            {
                using var body = new StringContent($"{{\"command\":\"{command}\"}}", Encoding.UTF8, "application/json");
                using var response = await _clients.PostAsync(UriOf(client, "/api"), body, patience.Token).ConfigureAwait(false);
                var text = await response.Content.ReadAsStringAsync(patience.Token).ConfigureAwait(false);
                answers[command] = Parse(text) ?? JsonValue.Create(text);
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UriFormatException or OperationCanceledException &&
            !ct.IsCancellationRequested)
        {
            problems.Enqueue($"client {client.Client} ({client.Address}:{client.ControlPort}): {e.Message}");
        }
        if (answers.Count > 0)
        {
            Redact(answers, SecretKey());
            entries[directory + "state.json"] = Encoding.UTF8.GetBytes(answers.ToJsonString(Json));
        }
        return entries;
    }

    private static Uri UriOf(DiscoveredClient client, string path) =>
        new(string.Create(CultureInfo.InvariantCulture, $"http://{client.Address}:{client.ControlPort}{path}"));

    // --- files ---------------------------------------------------------------

    private static void AddLog(ZipArchive zip, string entry, string path, ConcurrentQueue<string> problems)
    {
        try
        {
            // The writer has it open, and may rotate it meanwhile.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            file.Seek(-Math.Min(file.Length, MaxLogBytes), SeekOrigin.End);
            using var target = zip.CreateEntry(entry).Open();
            file.CopyTo(target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problems.Enqueue($"{entry}: {e.Message}");
        }
    }

    // Unreadable as JSON it stays out: its secrets could not be found.
    private static void AddJsonFile(ZipArchive zip, string entry, string path, ConcurrentQueue<string> problems)
    {
        try
        {
            if (Parse(File.ReadAllText(path)) is { } json)
            {
                Redact(json, ConfigSecretKey());
                Add(zip, entry, Encoding.UTF8.GetBytes(json.ToJsonString(Json)));
            }
            else
            {
                problems.Enqueue($"{entry}: not JSON, left out");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problems.Enqueue($"{entry}: {e.Message}");
        }
    }

    private static void Add(ZipArchive zip, string path, byte[] bytes)
    {
        using var stream = zip.CreateEntry(path).Open();
        stream.Write(bytes);
    }

    private static JsonNode? Parse(string text)
    {
        try
        {
            // As the config is read: comments and trailing commas allowed.
            return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
                AllowDuplicateProperties = false,
            });
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Every text whose key names a secret, and the login inside a URL.
    internal static void Redact(JsonNode node, Regex secret)
    {
        if (node is JsonObject map)
        {
            foreach (var (key, value) in map.ToList())
            {
                if (value is JsonValue && value.GetValueKind() == JsonValueKind.String)
                {
                    var text = value.GetValue<string>();
                    if (text.Length > 0 && secret.IsMatch(key))
                        map[key] = Removed;
                    else if (UrlLogin().IsMatch(text))
                        map[key] = UrlLogin().Replace(text, "://" + Removed + "@");
                }
                else if (value is not null)
                {
                    Redact(value, secret);
                }
            }
        }
        else if (node is JsonArray list)
        {
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i] is JsonValue value && value.GetValueKind() == JsonValueKind.String)
                    list[i] = UrlLogin().Replace(value.GetValue<string>(), "://" + Removed + "@");
                else if (list[i] is { } inner)
                    Redact(inner, secret);
            }
        }
    }

    // Never empty, a path or a parent directory.
    private static string FileName(string name)
    {
        var safe = Unsafe().Replace(name, "_");
        return safe.Length > 80 ? safe[..80] : safe.Trim('.').Length == 0 ? "_" : safe;
    }

    // In a config also a streaming service's app; a clientId elsewhere is a room.
    [GeneratedRegex("secret|password|token|key|appId|partnerId|clientId",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ConfigSecretKey();

    [GeneratedRegex("secret|password|token|psk",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretKey();

    [GeneratedRegex("://[^/@\\s]+@", RegexOptions.CultureInvariant)]
    private static partial Regex UrlLogin();

    [GeneratedRegex("[^A-Za-z0-9._-]", RegexOptions.CultureInvariant)]
    private static partial Regex Unsafe();
}
