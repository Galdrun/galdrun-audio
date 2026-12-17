using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Multiroom.Server.Web.Api;

namespace Multiroom.Server.Tests;

// A backup: the zip of the parts asked for, what a zip holds, and an import
// that sends the rooms' and the core's parts at once and restores the
// server's at the next start.
public sealed partial class ApiTests
{
    [Fact]
    public async Task A_backup_holds_the_parts_asked_for_and_its_import_restores_them()
    {
        // Not restarted by itself: the test restarts it.
        await StartAsync(services: s => s.AddSingleton(new BackupOptions(Path.Combine(_dir.Path, "data"), "test", false)));
        _core.Answer("client.getLeds", _ => new JsonObject { ["client"] = "roomA", ["supported"] = true, ["off"] = true });
        _core.Answer("client.setLeds", p => new JsonObject { ["client"] = "roomA", ["supported"] = true, ["off"] = p["off"]!.DeepClone() });
        await Ok(HttpMethod.Post, "users", """{"name":"Alice"}""");
        await Ok(HttpMethod.Patch, "rooms/roomA", """{"outputLatencyMs":40}""");

        await Refused(HttpMethod.Get, "backup", HttpStatusCode.BadRequest, "invalidArgument", "name at least one part");
        await Refused(HttpMethod.Get, "backup?parts=users,nothing", HttpStatusCode.BadRequest, "invalidArgument",
            "no backup part nothing");
        using var response = await Http.GetAsync("backup?parts=users,rooms,coreAudio", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType!.MediaType);
        var bytes = await response.Content.ReadAsByteArrayAsync(Ct);
        using (var zip = new ZipArchive(new MemoryStream(bytes)))
        {
            var manifest = JsonNode.Parse(zip.GetEntry("manifest.json")!.Open())!;
            Assert.Equal(["users", "coreAudio", "rooms"],
                manifest["parts"]!.AsArray().Select(p => p!.GetValue<string>()));
            Assert.Contains("Alice", new StreamReader(zip.GetEntry("server/db/household_user.json")!.Open()).ReadToEnd(),
                StringComparison.Ordinal);
            var room = JsonNode.Parse(zip.GetEntry("clients/rooms.json")!.Open())![0]!;
            Assert.Equal(("roomA", 40), (room["client"]!.GetValue<string>(), room["outputLatencyMs"]!.GetValue<int>()));
            Assert.Equal(1000, JsonNode.Parse(zip.GetEntry("core/audio.json")!.Open())!["startDelayMs"]!.GetValue<int>());
            Assert.Null(zip.GetEntry("server/db/playlist.json"));
        }

        var inspected = await Upload("backup/inspect", bytes);
        Assert.Equal(["users", "coreAudio", "rooms"], inspected["parts"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.Equal("roomA", inspected["rooms"]![0]!["client"]!.GetValue<string>());
        Assert.True(inspected["targets"]![0]!["connected"]!.GetValue<bool>());

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, "users/Alice")).Status);
        await Ok(HttpMethod.Patch, "rooms/roomA", """{"outputLatencyMs":5}""");
        var refused = await Upload("backup/import", bytes, ("parts", "playlists"), HttpStatusCode.BadRequest);
        Assert.Equal("the backup holds no part playlists", refused["message"]!.GetValue<string>());

        var imported = await Upload("backup/import", bytes, ("parts", "users,rooms,coreAudio"));
        Assert.Equal(["rooms", "coreAudio"], imported["applied"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.Equal(["users"], imported["staged"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.Equal("manual", imported["restart"]!.GetValue<string>());
        Assert.Equal(40, (await Ok(HttpMethod.Get, "rooms/roomA"))["desired"]!["outputLatencyMs"]!.GetValue<int>());
        Assert.Contains(_core.All, r => r.Command == "audio.configure");
        Assert.Contains(_core.All, r => r is { Command: "client.setLeds", Params: """{"client":"roomA","off":true}""" });
        Assert.True(File.Exists(Path.Combine(_dir.Path, "data", "restore", "before-import.zip")));
        var again = await Upload("backup/import", bytes, ("parts", "users"), HttpStatusCode.Conflict);
        Assert.Equal("conflict", again["error"]!.GetValue<string>());

        // The restart: the staged users are back before anything reads them.
        await _host!.StopAsync(Ct);
        _host.Dispose();
        _host = null;
        _http!.Dispose();
        await StartAsync();
        Assert.Equal(["Alice"], (await Ok(HttpMethod.Get, "users")).AsArray().Select(u => u!["name"]!.GetValue<string>()));
        Assert.False(File.Exists(Path.Combine(_dir.Path, "data", "restore", "pending.json")));
    }

    private async Task<JsonNode> Upload(string path, byte[] zip, (string Name, string Value)? field = null,
        HttpStatusCode status = HttpStatusCode.OK)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(zip);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        form.Add(file, "file", "backup.zip");
        if (field is { } f)
            form.Add(new StringContent(f.Value), f.Name);
        using var response = await Http.PostAsync(path, form, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"POST {path}: {(int)response.StatusCode} {text}");
        return JsonNode.Parse(text)!;
    }
}
