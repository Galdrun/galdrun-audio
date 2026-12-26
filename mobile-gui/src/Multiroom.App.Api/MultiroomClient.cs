using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Multiroom.App.Api;

public sealed class ApiException(HttpStatusCode status, string code, string message, string? serverMessage = null) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    public string Code { get; } = code;
    // The server's own words, kept for the callers that may show them (a backup's refusal); Message is what is shown.
    public string? ServerMessage { get; } = serverMessage;
}

// A client is one immutable connection configuration. Replace the whole session on address/token changes.
public sealed partial class MultiroomClient : IDisposable
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // A list entry's item names its kind; where it does, it does not matter.
        AllowOutOfOrderMetadataProperties = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, false) }
    };
    private readonly HttpClient _http;
    private readonly string? _token;
    public Uri BaseUri { get; }

    public MultiroomClient(string address, string? token = null, HttpMessageHandler? handler = null)
    {
        BaseUri = NormalizeAddress(address);
        if (token?.Any(char.IsControl) == true) throw new ArgumentException("The API token contains invalid control characters.");
        _token = string.IsNullOrWhiteSpace(token) ? null : token;
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false }, true)
        { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static Uri NormalizeAddress(string address)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.Port is >= 4711 and <= 4714 || uri.AbsolutePath.TrimEnd('/') is not ("" or "/api/v1"))
            throw new ArgumentException("Enter the high-end server HTTP(S) address, using its outward API port (normally 4725).");
        return new Uri(uri.GetLeftPart(UriPartial.Authority) + "/api/v1/");
    }

    public static string Escape(string value) => Uri.EscapeDataString(value);
    internal HttpRequestMessage Request(HttpMethod method, string path, object? body = null)
    {
        if (path.StartsWith('/') || path.Contains("://", StringComparison.Ordinal) || path.Split('?')[0].Split('/').Contains(".."))
            throw new ArgumentException("Only relative API routes are accepted.");
        var request = new HttpRequestMessage(method, new Uri(BaseUri, path));
        if (_token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        return request;
    }

    internal async Task<HttpResponseMessage> OpenAsync(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        // Android's handler reports a dropped connection as a WebException, not the HttpRequestException every
        // caller handles: uncaught, it closed the app.
        // A cancelled request on Android fails as "Socket closed" (its connection is cut), not as cancelled: a
        // superseded read (a like's own refresh and the like.changed one) then showed "Cannot reach the server".
        try { response = await SendOnceMoreAsync(request, ct).ConfigureAwait(false); }
        catch (Exception e) when (ct.IsCancellationRequested && e is not OperationCanceledException)
        { throw new OperationCanceledException(e.Message, e, ct); }
        catch (WebException e) { throw new HttpRequestException(e.Message, e); }
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            ApiError? error = null;
            try { error = await response.Content.ReadFromJsonAsync<ApiError>(Json, ct).ConfigureAwait(false); }
            catch (Exception e) when (e is JsonException or IOException or WebException) { }
            // Do not display server messages that may echo user-entered secrets (validation can echo input).
            var message = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "The server requires a valid API token.",
                HttpStatusCode.Forbidden => "Access was refused. Check the account credentials.",
                HttpStatusCode.NotFound => "This item no longer exists. Refresh the page.",
                HttpStatusCode.Gone => "This media is no longer available.",
                // Why a client or its room refused ("Kitchen is disabled"); refused values are BadRequest, never this.
                HttpStatusCode.ServiceUnavailable when error is { Error: "unavailable", Message.Length: > 0 }
                    && request.RequestUri!.AbsolutePath.Contains("/api/v1/rooms/", StringComparison.Ordinal) => error.Message,
                HttpStatusCode.ServiceUnavailable => "The server or source is temporarily unavailable. Try again.",
                HttpStatusCode.BadRequest => "The server rejected the supplied values. Check the form and try again.",
                _ => "The server could not complete the request."
            };
            throw new ApiException(response.StatusCode, error?.Error ?? "httpError", message, error?.Message);
        }
    }

    // A connection kept for reuse that the server (or the network) closed meanwhile fails the request at once
    // ("socket closed"); Android sends a write on such a one and gives up. The request goes once more on a new
    // connection: it never reached the server, so a write is not done twice.
    private async Task<HttpResponseMessage> SendOnceMoreAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is { } content ? await content.ReadAsByteArrayAsync(ct).ConfigureAwait(false) : null;
        var type = request.Content?.Headers.ContentType;
        try { return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false); }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or WebException && Closed(e))
        {
            using var again = new HttpRequestMessage(request.Method, request.RequestUri);
            foreach (var header in request.Headers) again.Headers.TryAddWithoutValidation(header.Key, header.Value);
            if (body is not null) { again.Content = new ByteArrayContent(body); again.Content.Headers.ContentType = type; }
            return await _http.SendAsync(again, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
    }
    private static bool Closed(Exception e)
    {
        for (Exception? x = e; x is not null; x = x.InnerException)
            if (x.Message.Contains("Socket closed", StringComparison.OrdinalIgnoreCase) || x.Message.Contains("Connection reset", StringComparison.OrdinalIgnoreCase)
                || x.Message.Contains("unexpected end of stream", StringComparison.OrdinalIgnoreCase) || x is IOException)
                return true;
        return false;
    }

    // An answer's body, read after its headers: a connection cut in the middle of it fails as one that was never made
    // (HttpRequestException, which every caller handles), and a cancelled read as cancelled, as OpenAsync has them.
    private static async Task<T> BodyAsync<T>(Func<Task<T>> read, CancellationToken ct)
    {
        try { return await read().ConfigureAwait(false); }
        catch (Exception e) when (ct.IsCancellationRequested && e is not OperationCanceledException)
        { throw new OperationCanceledException(e.Message, e, ct); }
        catch (Exception e) when (e is IOException or WebException) { throw new HttpRequestException(e.Message, e); }
    }

    public async Task<T> GetAsync<T>(string path, CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = Request(HttpMethod.Get, path);
        using var response = await OpenAsync(request, timeout.Token).ConfigureAwait(false);
        try { return await BodyAsync(() => response.Content.ReadFromJsonAsync<T>(Json, timeout.Token), timeout.Token).ConfigureAwait(false)
            ?? throw new JsonException("Empty response."); }
        catch (JsonException) { throw new ApiException(response.StatusCode, "invalidResponse", "The server returned an unexpected response."); }
    }

    // 30 s unless the caller gives more (an AI command runs for as long as the agent's limit allows).
    internal async Task<JsonElement?> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct, TimeSpan? within = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(within ?? TimeSpan.FromSeconds(30));
        using var request = Request(method, path, body);
        using var response = await OpenAsync(request, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NoContent) return null;
        try { return await BodyAsync(() => response.Content.ReadFromJsonAsync<JsonElement>(Json, timeout.Token), timeout.Token).ConfigureAwait(false); }
        catch (JsonException) { throw new ApiException(response.StatusCode, "invalidResponse", "The server returned an unexpected response."); }
    }

    // Any route's JSON as the server answers it, for the settings pages (Settings, Providers), whose shapes follow
    // the server's own and are read field by field.
    public Task<JsonElement> JsonAsync(string path, CancellationToken ct) => GetAsync<JsonElement>(path, ct);
    public Task<JsonElement?> SendJsonAsync(HttpMethod method, string path, object? body, CancellationToken ct) => SendAsync(method, path, body, ct);
    // An agent command (POST ai/commands): its rounds and tools take tens of seconds; the agent's own limit
    // (agent.timeoutSeconds, at most 600) bounds it on the server. Cut off sooner, the app hung up on a command
    // still working.
    public static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(10);
    public Task<JsonElement?> CommandAsync(object body, CancellationToken ct) => SendAsync(HttpMethod.Post, "ai/commands", body, ct, CommandTimeout);
    public Task<ServerStatus> StatusAsync(CancellationToken ct) => GetAsync<ServerStatus>("status", ct);
    public Task<IReadOnlyList<ProviderView>> ProvidersAsync(CancellationToken ct) => GetAsync<IReadOnlyList<ProviderView>>("providers", ct);
    public Task<IReadOnlyList<ZoneView>> ZonesAsync(CancellationToken ct) => GetAsync<IReadOnlyList<ZoneView>>("zones", ct);
    public Task<IReadOnlyList<RoomView>> RoomsAsync(CancellationToken ct) => GetAsync<IReadOnlyList<RoomView>>("rooms", ct);
    public Task<BrowsePage> BrowseAsync(string provider, string? node, int offset, string? sort, string? filter,
        string? letter, CancellationToken ct) => GetAsync<BrowsePage>($"providers/{Escape(provider)}/browse?limit=60&offset={offset}" +
            (node is null ? "" : $"&node={Escape(node)}") + (sort is null ? "" : $"&sort={Escape(sort)}") +
            (string.IsNullOrEmpty(filter) ? "" : $"&filter={Escape(filter)}") + (letter is null ? "" : $"&letter={Escape(letter)}"), ct);
    // types: tracks, albums, artists, playlists, stations or books (comma-separated; all but books when null);
    // mediaType: music, audiobook or radio, which the server filters the tracks by; provider: the one source
    // to ask (every one when null).
    public Task<SearchResult> SearchAsync(string query, int offset, string? types, string? mediaType, string? provider, CancellationToken ct) =>
        GetAsync<SearchResult>($"search?q={Escape(query)}&offset={offset}&limit=60" +
            (types is null ? "" : $"&types={Escape(types)}") + (mediaType is null ? "" : $"&mediaType={Escape(mediaType)}") +
            (provider is null ? "" : $"&providers={Escape(provider)}"), ct);
    public Task<JsonElement?> TransportAsync(string zone, string action, long? item, CancellationToken ct)
    {
        if (action is not ("play" or "pause" or "stop" or "previous" or "next")) throw new ArgumentException("Unknown transport action.");
        return SendAsync(HttpMethod.Post, $"zones/{Escape(zone)}/{action}", action == "play" && item is not null ? new { item } : null, ct);
    }
    public Task<JsonElement?> SeekAsync(string zone, long item, long positionMs, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"zones/{Escape(zone)}/seek", new { item, positionMs }, ct);
    public Task<JsonElement?> QueueAsync(string zone, AddItems items, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"zones/{Escape(zone)}/queue/items", items, ct);
    public Task<JsonElement?> QueueModeAsync(string zone, RepeatMode? repeat, bool? shuffle, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"zones/{Escape(zone)}/queue", new { repeat, shuffle }, ct);
    public Task<JsonElement?> MoveQueueAsync(string zone, long item, int index, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"zones/{Escape(zone)}/queue/items/{item}", new { index }, ct);
    // The queue as a stored playlist at the top level; 409 alreadyExists for a name in use, unless overwrite.
    public Task<QueueSaved> SaveQueueAsync(string zone, string name, bool overwrite, CancellationToken ct) =>
        SendTypedAsync<QueueSaved>(HttpMethod.Post, $"zones/{Escape(zone)}/queue/save", new { name, overwrite }, ct);
    public Task<JsonElement?> RemoveQueueAsync(string zone, long item, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, $"zones/{Escape(zone)}/queue/items/{item}", null, ct);
    public Task<JsonElement?> ClearQueueAsync(string zone, bool keepCurrent, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"zones/{Escape(zone)}/queue/clear", new { keepCurrent }, ct);
    public Task<JsonElement?> RemoveQueueItemsAsync(string zone, IReadOnlyCollection<long> items, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"zones/{Escape(zone)}/queue/clear", new { items }, ct);
    public Task<JsonElement?> SetClientsAsync(string zone, IReadOnlyList<string> clients, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, $"zones/{Escape(zone)}/clients", new { clients }, ct);
    public Task<JsonElement?> SetRoomVolumeAsync(string client, double volume, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"rooms/{Escape(client)}", new { volume }, ct);
    public Task<ZoneView> SetAutoFillAsync(string zone, bool enabled, CancellationToken ct) =>
        SendTypedAsync<ZoneView>(HttpMethod.Patch, $"zones/{Escape(zone)}", new { autoFill = new { enabled } }, ct);
    public Task<ZoneView> SetZoneVolumeAsync(string zone, double? volume, bool? muted, CancellationToken ct) =>
        SendTypedAsync<ZoneView>(HttpMethod.Patch, $"zones/{Escape(zone)}", new { volume, muted }, ct);
    // Minutes from now (1 to 720); 0 switches it off.
    public async Task<SleepTimerView> SetSleepTimerAsync(string zone, int minutes, CancellationToken ct)
    {
        var path = $"zones/{Escape(zone)}/sleep-timer";
        var result = minutes > 0 ? await SendAsync(HttpMethod.Put, path, new { minutes }, ct).ConfigureAwait(false)
            : await SendAsync(HttpMethod.Delete, path, null, ct).ConfigureAwait(false);
        try { return result?.Deserialize<SleepTimerView>(Json) ?? throw new JsonException(); }
        catch (JsonException) { throw new ApiException(HttpStatusCode.OK, "invalidResponse", "The server returned an unexpected response."); }
    }
    public void Dispose() => _http.Dispose();
}
