using System.Net;
using Avalonia.Headless.XUnit;
using Multiroom.App.Api;

namespace Multiroom.App.Tests;

// Settings → Backup: the parts the server offers, the zip of those switched on, a file's parts and rooms, and its
// import with the rooms mapped; a refusal shows the server's reason.
public sealed class SettingsBackupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Parts = """
        {"parts":[{"id":"playlists","group":"server","secret":false},{"id":"users","group":"server","secret":false},
          {"id":"secrets","group":"server","secret":true},{"id":"coreAudio","group":"core","secret":false},
          {"id":"rooms","group":"clients","secret":false}],"canRestart":true,"importPending":false}
        """;
    private const string Inspected = """
        {"created":"2026-12-17T15:29:15Z","serverVersion":"0.1.0","schemaVersion":33,"parts":["playlists","rooms"],
         "rooms":[{"client":"a1","name":"Kitchen"},{"client":"old","name":"Attic"}],
         "targets":[{"client":"a1","name":"Kitchen","connected":true},{"client":"b2","name":"Office","connected":false}]}
        """;

    [AvaloniaFact]
    public async Task Backup_exports_the_parts_switched_on_and_imports_the_files_parts_with_the_rooms_mapped()
    {
        var sent = new List<string>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (r, ct) =>
        {
            var path = r.RequestUri!.PathAndQuery["/api/v1/".Length..];
            var body = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
            sent.Add($"{r.Method} {Uri.UnescapeDataString(path)}");
            if (path == "backup/parts") return FakeHttp.Json(Parts);
            if (path.StartsWith("backup?", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([80, 75, 3, 4]) };
            if (path == "backup/inspect") return FakeHttp.Json(Inspected);
            sent.Add(body.Contains("""{"a1":"a1","old":"b2"}""", StringComparison.Ordinal) ? "rooms mapped" : "rooms missing");
            return FakeHttp.Json("""{"applied":["rooms"],"staged":["playlists"],"restart":"manual","coreRestartPending":false,"warnings":["b2: not connected"]}""");
        }));
        var shell = new ShellViewModel(preferencesPath: Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        // One request at a time, as the shell's lock: a request started inside another would wait for itself.
        var gate = new SemaphoreSlim(1);
        async Task OneAtATime(Func<MultiroomClient, CancellationToken, Task> request)
        {
            await gate.WaitAsync(Ct);
            try { await request(api, Ct); } finally { gate.Release(); }
        }
        var settings = new SettingsViewModel(OneAtATime, shell);

        settings.OpenSectionCommand.Execute(SettingsViewModel.Backup);
        await Until(() => settings.ExportParts.Count == 5);
        // Two rows, each a page of its own; back returns to the rows, then to Settings.
        Assert.True(settings.IsBackupMenu);
        settings.OpenBackupPageCommand.Execute(SettingsViewModel.ExportPage);
        Assert.Equal(("Save a backup", true), (settings.Heading, settings.IsExportPage));
        Assert.True(settings.CloseBackupPage());
        Assert.Equal(("Backup", true), (settings.Heading, settings.IsBackupMenu));
        Assert.False(settings.CloseBackupPage());
        settings.OpenBackupPageCommand.Execute(SettingsViewModel.ExportPage);
        Assert.Equal(["Server", "", "", "Core", "Rooms"], settings.ExportParts.Select(p => p.GroupTitle));
        Assert.False(settings.ExportParts.Single(p => p.Id == "secrets").IsChecked); // Never unless asked for.
        settings.ExportParts.Single(p => p.Id == "users").IsChecked = false;
        Assert.Equal([80, 75, 3, 4], await settings.ExportBackupAsync());
        Assert.Contains("GET backup?parts=playlists,coreAudio,rooms", sent);

        settings.OpenBackupPageCommand.Execute(SettingsViewModel.ImportPage);
        Assert.Equal("Restore a backup", settings.Heading);
        await settings.InspectBackupAsync([80, 75, 3, 4], "b.zip").WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(settings.HasImport);
        Assert.Equal(["playlists", "rooms"], settings.ImportParts.Select(p => p.Id)); // Only what the file holds.
        Assert.True(settings.ShowRoomMapping);
        Assert.Equal(["a1", ""], settings.ImportRooms.Select(r => r.Target.Value)); // Same id, else not restored.
        Assert.Equal("Office (offline)", settings.ImportRooms[0].Targets[2].Label);
        settings.ImportRooms[1].Target = settings.ImportRooms[1].Targets[2];
        settings.ImportParts.Single(p => p.Id == "rooms").IsChecked = false;
        Assert.False(settings.ShowRoomMapping); // Only while the rooms' part is picked.
        settings.ImportParts.Single(p => p.Id == "rooms").IsChecked = true;

        await settings.ImportBackupCommand.ExecuteAsync(null); // Asks first.
        Assert.DoesNotContain("POST backup/import", sent);
        await settings.ImportBackupCommand.ExecuteAsync(null);
        Assert.Contains("rooms mapped", sent);
        Assert.False(settings.HasImport);
        Assert.StartsWith("Imported. The server runs as a Windows service", settings.BackupNote, StringComparison.Ordinal);
        Assert.Equal(["b2: not connected"], settings.BackupWarnings);

        // Nothing picked: nothing sent.
        await settings.InspectBackupAsync([80, 75, 3, 4], "b.zip");
        settings.ImportParts.Single(p => p.Id == "playlists").IsChecked = false;
        settings.ImportParts.Single(p => p.Id == "rooms").IsChecked = false;
        Assert.DoesNotContain(settings.ImportParts, p => p.IsChecked);
        await settings.ImportBackupCommand.ExecuteAsync(null);
        Assert.Equal("Pick at least one part.", settings.BackupNote);
    }

    [AvaloniaFact]
    public async Task A_refused_backup_shows_the_servers_reason()
    {
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) => Task.FromResult(
            r.RequestUri!.AbsolutePath.EndsWith("/parts", StringComparison.Ordinal)
                ? FakeHttp.Json(Parts)
                : FakeHttp.Json("""{"error":"invalidArgument","message":"not a backup: the file is not a zip"}""", HttpStatusCode.BadRequest))));
        var shell = new ShellViewModel(preferencesPath: Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var settings = new SettingsViewModel(a => a(api, Ct), shell);
        await settings.InspectBackupAsync([1, 2, 3], "x.zip");
        Assert.False(settings.HasImport);
        Assert.Equal("not a backup: the file is not a zip", settings.BackupNote);
    }

    // Settings → Logging: the server's diagnostics zip, or why there is none.
    [AvaloniaFact]
    public async Task Diagnostics_are_the_servers_zip_or_a_note()
    {
        var refused = false;
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) => Task.FromResult(
            r.RequestUri!.AbsolutePath != "/api/v1/diagnostics" || refused
                ? FakeHttp.Json("""{"error":"notFound","message":"no route"}""", HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([80, 75, 3, 4]) })));
        var shell = new ShellViewModel(preferencesPath: Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var settings = new SettingsViewModel(a => a(api, Ct), shell);
        Assert.Equal([80, 75, 3, 4], await settings.ExportDiagnosticsAsync());
        Assert.Equal(("", false), (settings.DiagnosticsNote, settings.IsDiagnosticsBusy));
        settings.DiagnosticsSaved("d.zip");
        Assert.Contains("d.zip", settings.DiagnosticsNote, StringComparison.Ordinal);
        refused = true;
        Assert.Null(await settings.ExportDiagnosticsAsync());
        Assert.NotEqual("", settings.DiagnosticsNote);
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            await Task.Delay(10, Ct);
        }
    }
}
