using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Multiroom.Server.Tests;

// The diagnostics zip: logs, config without secrets, live views and what each
// client answered; what could not be had is named, not fatal.
public sealed partial class ApiTests
{
    [Fact]
    public async Task Diagnostics_hold_the_logs_and_the_clients_but_no_secret()
    {
        using var client = new HttpListener();
        var port = FreePort();
        client.Prefixes.Add($"http://127.0.0.1:{port}/");
        client.Start();
        var serving = ServeClientAsync(client);
        _core.Answer("discovery.clients", _ => new JsonObject
        {
            ["clients"] = new JsonArray(Beacon("../kitchen", port, true), Beacon("gone", port, false),
                Beacon("dead", FreePort(), true)),
            ["forgotten"] = 0,
        });
        _dir.Write("core.log", "core line\n");
        _dir.Write("core.log.1", "older core line\n");
        await StartAsync(sections: """
            , "providers": { "qobuz": { "appId": "qobuz-app", "appSecret": "qobuz-secret" } },
              "ai": { "providers": [ { "id": "openai", "apiKey": "ai-secret" } ] }
            """, logs: """, "logs": [ { "name": "core", "path": "core.log" } ] """);

        using var response = await Http.GetAsync("diagnostics", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType!.MediaType);
        Assert.StartsWith("galdrun-diagnostics-", response.Content.Headers.ContentDisposition!.FileName!.Trim('"'),
            StringComparison.Ordinal);
        using var zip = new ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync(Ct)));
        var files = zip.Entries.ToDictionary(e => e.FullName, e => new StreamReader(e.Open()).ReadToEnd());

        Assert.Contains("LibraryIndexer", files["logs/server.log"], StringComparison.Ordinal);
        Assert.Equal("core line\n", files["logs/core.log"]);
        Assert.Equal("older core line\n", files["logs/core.log.1"]);
        Assert.Equal("the client's log", files["clients/01-.._kitchen/client.log"]);
        var state = JsonNode.Parse(files["clients/01-.._kitchen/state.json"])!;
        Assert.Equal("status", state["status"]!["command"]!.GetValue<string>());
        Assert.Equal("room", state["status"]!["clientId"]!.GetValue<string>());
        Assert.False(files.ContainsKey("clients/02-gone/state.json"));
        foreach (var name in "status system rooms zones queues settings events".Split(' '))
            Assert.True(files.ContainsKey($"server/{name}.json"), name);
        Assert.True(files.ContainsKey("core/status.json"));

        var problems = JsonNode.Parse(files["manifest.json"])!["problems"]!.AsArray().Select(p => p!.GetValue<string>()).ToList();
        Assert.Contains(problems, p => p.StartsWith("client gone: no recent beacon", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("client dead (127.0.0.1:", StringComparison.Ordinal));
        Assert.Contains("\"port\"", files["config/server.json"], StringComparison.Ordinal);
        Assert.All(files, f =>
        {
            foreach (var secret in "qobuz-app qobuz-secret ai-secret url-secret wifi-secret".Split(' '))
                Assert.DoesNotContain(secret, f.Value, StringComparison.Ordinal);
        });
        client.Stop();
        await serving;
    }

    private static JsonObject Beacon(string client, int port, bool present) => new()
    {
        ["client"] = client,
        ["address"] = "127.0.0.1",
        ["controlPort"] = port,
        ["protocolVersion"] = 2,
        ["present"] = present,
        ["lastSeenMsAgo"] = 500,
        ["firstSeenMsAgo"] = 9000,
        ["beacons"] = 5,
        ["connected"] = present,
    };

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private static async Task ServeClientAsync(HttpListener listener)
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                return;
            }
            var answer = "the client's log";
            if (context.Request.Url!.AbsolutePath == "/api")
            {
                var request = JsonNode.Parse(await new StreamReader(context.Request.InputStream).ReadToEndAsync())!;
                answer = new JsonObject
                {
                    ["ok"] = true,
                    ["command"] = request["command"]!.DeepClone(),
                    ["clientId"] = "room",
                    ["source"] = "http://me:url-secret@nas/a.flac",
                    ["wifi"] = new JsonObject { ["password"] = "wifi-secret" },
                }.ToJsonString();
            }
            await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(answer));
            context.Response.Close();
        }
    }
}
