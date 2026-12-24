using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Multiroom.Server.Library;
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

    // Two servers number their tracks each on its own: what is restored still
    // names the same files, scanned before the import, after it or renamed,
    // and what the import does not replace is left as it was.
    [Fact]
    public async Task A_backup_restored_onto_another_library_names_the_same_files()
    {
        var music = Path.Combine(_dir.Path, "music");
        var away = Directory.CreateDirectory(Path.Combine(_dir.Path, "away")).FullName;
        string In(string directory, string name) => Path.Combine(directory, name + ".wav");
        Directory.CreateDirectory(music);
        foreach (var name in new[] { "Alpha", "Bravo", "Charlie" })
            LibraryTests.WriteTrack(In(music, name), name, name + " Artist", name + " Album");
        // One book of two discs, met in this order here and in the other there.
        LibraryTests.WriteTrack(In(music, "Disc1"), "Part 1", "Narrator", "Saga CD 1", 1, "Audiobook");
        LibraryTests.WriteTrack(In(music, "Disc2"), "Part 2", "Narrator", "Saga CD 2", 1, "Audiobook");

        await StartWithTracks(5);
        var playlist = (await Ok(HttpMethod.Post, "playlists", """{"name":"Mix"}"""))["id"]!.GetValue<long>();
        foreach (var name in new[] { "Alpha", "Bravo", "Charlie" })
        {
            var track = (await Found(name)).ToJsonString();
            await Ok(HttpMethod.Post, $"playlists/{playlist}/entries", $$"""{"tracks":[{{track}}]}""");
            await Ok(HttpMethod.Post, "likes", $$"""{"track":{{track}}}""");
        }
        await Ok(HttpMethod.Post, "zones/living/queue/items", $$"""{"tracks":[{{(await Found("Charlie")).ToJsonString()}}]}""");
        await Ok(HttpMethod.Post, $"playlists/{playlist}/entries",
            $$$"""{"node":{"provider":"local","id":"{{{await NodeOf("audiobooks", "Saga")}}}"}}""");
        foreach (var name in new[] { "Alpha", "Bravo" })
        {
            await Ok(HttpMethod.Post, "likes",
                $$$"""{"album":{"providerId":"local","providerItemId":"{{{await NodeOf("albums", name + " Album")}}}","title":"{{{name}}} Album"}}""");
            await Ok(HttpMethod.Post, "likes",
                $$$"""{"artist":{"providerId":"local","providerItemId":"{{{await NodeOf("artists", name + " Artist")}}}","name":"{{{name}}} Artist"}}""");
        }
        await Ok(HttpMethod.Post, "likes", $$$"""{"node":{"provider":"local","id":"{{{await NodeOf("audiobooks", "Saga")}}}"}}""");
        await Task.Delay(TimeSpan.FromSeconds(1.5), Ct); // PlaybackStore's debounce.
        var bytes = await Http.GetByteArrayAsync("backup?parts=playlists,likes,playback", Ct);
        await StopServer();

        // Another server: other files first, so the same numbers are other songs.
        Directory.Move(Path.Combine(_dir.Path, "data"), Path.Combine(_dir.Path, "data-before"));
        foreach (var name in new[] { "Alpha", "Bravo", "Charlie", "Disc1", "Disc2" })
            File.Move(In(music, name), In(away, name));
        foreach (var name in new[] { "Xray", "Yankee", "Zulu" })
            LibraryTests.WriteTrack(In(music, name), name, name + " Artist", name + " Album");
        await StartWithTracks(3);
        await Ok(HttpMethod.Post, "favorites", $$"""{"track":{{(await Found("Xray")).ToJsonString()}}}""");
        File.Move(In(away, "Alpha"), In(music, "Alpha"));
        File.Move(In(away, "Disc2"), In(music, "Disc2"));
        await Until(async () => await TryFind("Alpha") is not null && await TryFind("Part") is not null);
        await Upload("backup/import", bytes, ("parts", "playlists,likes,playback"));
        await StopServer();
        await StartWithTracks(5);

        File.Move(In(away, "Disc1"), In(music, "Disc1"));
        File.Move(In(away, "Bravo"), In(music, "Bravo"));
        File.Move(In(away, "Charlie"), In(music, "Renamed"));
        LibraryTests.WriteTrack(In(music, "Newcomer"), "Newcomer");
        await Until(async () => await TryFind("Bravo") is not null && await TryFind("Charlie") is not null &&
            await TryFind("Newcomer") is not null && Rows("SELECT title FROM track").Contains("Part 1"));

        Assert.Equal(["Alpha", "Bravo", "Renamed"], FilesOf("SELECT provider_item_id FROM playlist_item WHERE provider_item_id LIKE 'track:%' ORDER BY position"));
        Assert.Equal(["Alpha", "Bravo", "Renamed"], FilesOf("SELECT provider_item_id FROM liked WHERE kind = 'track' ORDER BY id"));
        Assert.Equal(["Alpha", "Bravo", "Renamed"],
            FilesOf("SELECT json_extract(snapshot, '$.providerItemId') FROM liked WHERE kind = 'track' ORDER BY id"));
        var saga = await NodeOf("audiobooks", "Saga");
        Assert.Equal([saga],
            Rows("SELECT provider_item_id FROM playlist_item WHERE provider_item_id NOT LIKE 'track:%' ORDER BY position"));
        Assert.Equal([await NodeOf("albums", "Alpha Album"), await NodeOf("artists", "Alpha Artist"),
                await NodeOf("albums", "Bravo Album"), await NodeOf("artists", "Bravo Artist"), saga],
            Rows("SELECT provider_item_id FROM liked WHERE kind <> 'track' ORDER BY id"));
        Assert.Equal(["Xray"], FilesOf("SELECT provider_item_id FROM favorite"));
        var queued = (await Ok(HttpMethod.Get, "zones/living/queue"))["items"]![0]!["item"]!["providerItemId"]!.GetValue<string>();
        Assert.Equal((await Found("Charlie"))["providerItemId"]!.GetValue<string>(), queued);

        async Task StartWithTracks(int count)
        {
            await StartAsync(services: s => s.AddSingleton(new BackupOptions(Path.Combine(_dir.Path, "data"), "test", false)));
            await Until(() => Task.FromResult(Rows("SELECT CAST(COUNT(*) AS TEXT) FROM track").Single() == count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        async Task StopServer()
        {
            await _host!.StopAsync(Ct);
            _host.Dispose();
            _host = null;
            _http!.Dispose();
        }

        async Task<JsonNode?> TryFind(string title) =>
            (await Ok(HttpMethod.Get, $"search?q={title}"))["items"]!["tracks"]!.AsArray()
                .FirstOrDefault(t => t!["providerId"]!.GetValue<string>() == "local")?.DeepClone();

        async Task<string> NodeOf(string list, string title) =>
            (await Ok(HttpMethod.Get, $"providers/local/browse?node={list}"))["nodes"]!.AsArray()
                .Single(n => n!["title"]!.GetValue<string>() == title)!["nodeId"]!.GetValue<string>();

        async Task<JsonNode> Found(string title) => (await TryFind(title))!;

        List<string> FilesOf(string sql) => [.. Rows(sql).Select(id =>
            Path.GetFileNameWithoutExtension(new LibraryCatalog(Library(), "local").PathOf(id).Value))];

        LibraryDatabase Library() => new(Path.Combine(_dir.Path, "data", "library.db"));

        List<string> Rows(string sql)
        {
            using var connection = Library().Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            var rows = new List<string>();
            while (reader.Read())
                rows.Add(reader.GetString(0));
            return rows;
        }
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
