using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// A part of a backup, switched on to go into the zip or to come back from it. GroupTitle stands over the first of
// each group (Server, Core, Rooms).
public sealed partial class BackupPartChoice(string id, string label, bool secret) : ObservableObject
{
    public string Id { get; } = id;
    public string Label { get; } = label;
    public bool Secret { get; } = secret;
    public string GroupTitle { get; init; } = "";
    public bool HasGroupTitle => GroupTitle.Length > 0;
    // The secrets only when asked for: they are in the zip unencrypted.
    [ObservableProperty] private bool _isChecked = !secret;
}

// A room of the backup and the room here that takes its settings (Value "" for none).
public sealed partial class BackupRoomChoice(string client, string name, IReadOnlyList<SettingOption> targets, SettingOption target)
    : ObservableObject
{
    public string Client { get; } = client;
    public string Name { get; } = name;
    public IReadOnlyList<SettingOption> Targets { get; } = targets;
    [ObservableProperty] private SettingOption _target = target;
}

// Settings → Backup, as the web interface's: the server's data, the core's audio settings and every room's as a zip
// (GET backup?parts=), and back (POST backup/inspect, then backup/import). The import lists only the parts the zip
// holds. The files themselves are the view's (the system's pickers).
public sealed partial class SettingsViewModel
{
    public const string Backup = "Backup";
    private const string BackupIcon = "M 3,4 L 21,4 L 21,9 L 3,9 Z M 5,9 L 5,20 L 19,20 L 19,9 M 10,13 L 14,13";

    private static readonly Dictionary<string, string> BackupGroups = new()
    {
        ["server"] = "Server", ["core"] = "Core", ["clients"] = "Rooms",
    };
    private static readonly Dictionary<string, string> BackupLabels = new()
    {
        ["playlists"] = "Playlists and their folders",
        ["favorites"] = "Favourites",
        ["stations"] = "Radio stations and their folders",
        ["likes"] = "Likes",
        ["users"] = "Listeners, server name and pictures",
        ["bookPositions"] = "Audiobook positions",
        ["history"] = "Play history",
        ["timedPlays"] = "Timed plays",
        ["libraryFolders"] = "Music library folders",
        ["playback"] = "Zones, queues, room levels, playback settings and equalizer profiles",
        ["settings"] = "Server settings: log level, GUI, selected core, artwork",
        ["ai"] = "AI settings, instructions and MCP clients",
        ["secrets"] = "Sign-ins, API keys and passwords",
        ["coreAudio"] = "Core audio settings and resampler",
        ["rooms"] = "Room settings: name, device, buffer, volume control, equalizer, latency, buttons, LEDs, idle delays",
    };

    // The server's parts, in its order: (id, group, secret).
    private IReadOnlyList<(string Id, string Group, bool Secret)> _backupCatalog = [];
    public ObservableCollection<BackupPartChoice> ExportParts { get; } = [];
    public ObservableCollection<BackupPartChoice> ImportParts { get; } = [];
    public ObservableCollection<BackupRoomChoice> ImportRooms { get; } = [];
    public ObservableCollection<string> BackupWarnings { get; } = [];
    [ObservableProperty] private string _backupNote = "";
    [ObservableProperty] private bool _isBackupBusy;
    [ObservableProperty] private bool _hasImport;
    [ObservableProperty] private string _importFileNote = "";
    [ObservableProperty] private bool _showRoomMapping;
    private byte[]? _importZip;

    // The Backup section's two rows, each opening a page of its own (back returns to the rows): saving a backup and
    // restoring one.
    public const string ExportPage = "export", ImportPage = "import";
    public const string ExportIcon = "M 12,4 L 12,15 M 7.5,10.5 L 12,15 L 16.5,10.5 M 4,19 L 20,19";
    public const string ImportIcon = "M 12,15 L 12,4 M 7.5,8.5 L 12,4 L 16.5,8.5 M 4,19 L 20,19";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Heading), nameof(IsBackupMenu), nameof(IsExportPage), nameof(IsImportPage))]
    private string? _backupPage;
    public bool IsBackupMenu => BackupPage is null;
    public bool IsExportPage => BackupPage == ExportPage;
    public bool IsImportPage => BackupPage == ImportPage;
    public override string Heading => Section == Backup && BackupPage is { } page
        ? page == ExportPage ? "Save a backup" : "Restore a backup"
        : base.Heading;
    // A page opens as new: nothing said before, no file picked before.
    [RelayCommand] private void OpenBackupPage(string page)
    {
        BackupNote = ""; BackupWarnings.Clear();
        HasImport = false; _importZip = null; ShowRoomMapping = false; ConfirmImport = false;
        BackupPage = page;
    }
    // Back on a backup page returns to the section's rows.
    public bool CloseBackupPage()
    {
        if (Section != Backup || BackupPage is null) return false;
        BackupPage = null;
        return true;
    }

    private Task LoadBackupPartsAsync() => Execute(ReadBackupPartsAsync);
    // Inside an Execute already: a second one would wait for the first's turn.
    private async Task ReadBackupPartsAsync(MultiroomClient api, CancellationToken ct)
    {
        var answer = await api.BackupPartsAsync(ct);
        _backupCatalog = ClientRow.Property(answer, "parts") is { ValueKind: JsonValueKind.Array } parts
            ? [.. parts.EnumerateArray().Select(p => (ClientRow.Text(p, "id") ?? "", ClientRow.Text(p, "group") ?? "", ClientRow.Flag(p, "secret") == true))
                .Where(p => p.Item1.Length > 0)]
            : [];
        Fill(ExportParts, _backupCatalog);
        if (ClientRow.Flag(answer, "importPending") == true) BackupNote = "An import is waiting for the server's restart.";
    }

    private static void Fill(ObservableCollection<BackupPartChoice> into, IEnumerable<(string Id, string Group, bool Secret)> parts)
    {
        into.Clear();
        var group = "";
        foreach (var (id, partGroup, secret) in parts)
        {
            into.Add(new BackupPartChoice(id, BackupLabels.GetValueOrDefault(id, id), secret)
            {
                GroupTitle = partGroup == group ? "" : BackupGroups.GetValueOrDefault(partGroup, partGroup),
            });
            group = partGroup;
        }
    }

    // The zip of the parts switched on; null (and a note) when there is none to make.
    public async Task<byte[]?> ExportBackupAsync()
    {
        var parts = ExportParts.Where(p => p.IsChecked).Select(p => p.Id).ToList();
        BackupWarnings.Clear();
        if (parts.Count == 0) { BackupNote = "Pick at least one part."; return null; }
        byte[]? zip = null;
        BackupNote = "";
        IsBackupBusy = true;
        try
        {
            await Execute(async (api, ct) =>
            {
                try { zip = await api.ExportBackupAsync(parts, ct); }
                catch (ApiException e) { BackupNote = e.Message; }
            });
        }
        finally { IsBackupBusy = false; }
        return zip;
    }

    public void BackupSaved(string name) => BackupNote = $"Saved {name}.";

    // A backup file picked: what it holds, its parts to pick and its rooms to give a room here.
    public async Task InspectBackupAsync(byte[] zip, string fileName)
    {
        HasImport = false; _importZip = null; ConfirmImport = false;
        BackupNote = ""; BackupWarnings.Clear();
        IsBackupBusy = true;
        try
        {
            await Execute(async (api, ct) =>
            {
                if (_backupCatalog.Count == 0) await ReadBackupPartsAsync(api, ct);
                JsonElement answer;
                try { answer = await api.InspectBackupAsync(zip, ct); }
                catch (ApiException e) { BackupNote = e.Message; return; }
                var held = ClientRow.Property(answer, "parts") is { ValueKind: JsonValueKind.Array } p
                    ? p.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToHashSet() : [];
                Fill(ImportParts, _backupCatalog.Where(c => held.Contains(c.Id)));
                foreach (var part in ImportParts) part.PropertyChanged += (_, _) => UpdateRoomMapping();

                var targets = ClientRow.Property(answer, "targets") is { ValueKind: JsonValueKind.Array } t
                    ? t.EnumerateArray().Select(x => new SettingOption(ClientRow.Text(x, "client") ?? "",
                        (ClientRow.Text(x, "name") ?? ClientRow.Text(x, "client") ?? "") + (ClientRow.Flag(x, "connected") == true ? "" : " (offline)"))).ToList()
                    : [];
                var none = new SettingOption("", "Not restored");
                IReadOnlyList<SettingOption> choices = [none, .. targets];
                ImportRooms.Clear();
                if (ClientRow.Property(answer, "rooms") is { ValueKind: JsonValueKind.Array } rooms)
                    foreach (var room in rooms.EnumerateArray())
                    {
                        var client = ClientRow.Text(room, "client") ?? "";
                        ImportRooms.Add(new BackupRoomChoice(client, ClientRow.Text(room, "name") ?? client, choices,
                            choices.FirstOrDefault(c => c.Value == client) ?? none));
                    }

                var made = DateTimeOffset.TryParse(ClientRow.Text(answer, "created"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var created)
                    ? $", made {created.ToLocalTime():g}" : "";
                ImportFileNote = $"{fileName}{made} by server {ClientRow.Text(answer, "serverVersion")}.";
                _importZip = zip;
                HasImport = ImportParts.Count > 0;
                if (!HasImport) BackupNote = "This backup holds nothing this server can import.";
                UpdateRoomMapping();
            });
        }
        finally { IsBackupBusy = false; }
    }

    private void UpdateRoomMapping() =>
        ShowRoomMapping = HasImport && ImportRooms.Count > 0 && ImportParts.Any(p => p.Id == "rooms" && p.IsChecked);

    // Asked once more first: each part picked replaces what is here.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ImportLabel))] private bool _confirmImport;
    public string ImportLabel => ConfirmImport ? "Sure? It replaces what is here" : "Import";
    [RelayCommand] private Task ImportBackupAsync()
    {
        var parts = ImportParts.Where(p => p.IsChecked).Select(p => p.Id).ToList();
        if (_importZip is not { } zip) return Task.CompletedTask;
        if (parts.Count == 0) { BackupNote = "Pick at least one part."; return Task.CompletedTask; }
        if (!ConfirmImport) { ConfirmImport = true; return Task.CompletedTask; }
        ConfirmImport = false;
        var rooms = parts.Contains("rooms") ? ImportRooms.ToDictionary(r => r.Client, r => r.Target.Value) : null;
        BackupNote = ""; BackupWarnings.Clear();
        return Execute(async (api, ct) =>
        {
            IsBackupBusy = true;
            try
            {
                var answer = await api.ImportBackupAsync(zip, parts, rooms, ct);
                HasImport = false; _importZip = null; ShowRoomMapping = false;
                var restart = ClientRow.Text(answer, "restart");
                if (ClientRow.Property(answer, "warnings") is { ValueKind: JsonValueKind.Array } warnings)
                    foreach (var warning in warnings.EnumerateArray().Select(w => w.GetString()).OfType<string>()) BackupWarnings.Add(warning);
                var core = ClientRow.Flag(answer, "coreRestartPending") == true
                    ? " Some core audio settings are used only after the core restarts (Core audio → Restart core)." : "";
                BackupNote = restart switch
                {
                    "now" => "Imported. The server restarts to restore its data…",
                    "manual" => "Imported. The server runs as a Windows service and cannot restart itself: restart the service to finish the import.",
                    _ => "Imported.",
                } + core + (BackupWarnings.Count > 0 ? $" {BackupWarnings.Count} settings were not restored:" : "");
                if (restart == "now") _ = AwaitBackupRestartAsync(api, core);
            }
            catch (ApiException e) { BackupNote = e.Message; }
            finally { IsBackupBusy = false; }
        });
    }

    // The old server answers importPending until it stops; the restarted one has restored the data before it answers.
    public TimeSpan BackupRestartWait { get; init; } = TimeSpan.FromMinutes(5);
    private async Task AwaitBackupRestartAsync(MultiroomClient api, string core)
    {
        for (var waited = TimeSpan.Zero; waited < BackupRestartWait; waited += TimeSpan.FromSeconds(2))
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            try
            {
                if (ClientRow.Flag(await api.BackupPartsAsync(CancellationToken.None), "importPending") == true) continue;
            }
            catch (Exception e) when (e is ApiException or HttpRequestException or TaskCanceledException) { continue; } // Not back yet.
            BackupNote = "The server is back with the imported data." + core;
            await LoadAsync();
            return;
        }
        BackupNote = "The server has not come back yet. Check it, then open Settings again.";
    }
}
