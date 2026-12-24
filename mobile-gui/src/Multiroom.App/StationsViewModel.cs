using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// A row of My stations: a folder (FolderId) or a station.
public sealed record StationRow(string Name, string Detail, long FolderId = 0, RadioStation? Station = null)
{
    public bool IsFolder => Station is null;
}

// My stations, as the web interface's page: the household's own stations by stream URL (not TuneIn's), folders and
// stations as rows (a folder opens in place, back leaves it). A tap on a station opens it as a page of its own (play,
// its fields edited and saved together, moved to a folder or deleted); a long press gives its play sheet. Stations are added one by one or
// imported from an M3U or PLS file's text, both in a popup; folders as the Playlists page's.
public sealed partial class StationsViewModel(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute,
    Func<Func<MultiroomClient, CancellationToken, Task>, Task>? read = null) : ObservableObject
{
    private readonly Func<Func<MultiroomClient, CancellationToken, Task>, Task> _read = read ?? execute;
    // Its texts read again in another language (the shell, on a change).
    internal void Relocalize() => OnPropertyChanged(string.Empty);
    public const string Title = "My stations";
    private IReadOnlyList<PlaylistFolder> _folders = [];
    private IReadOnlyList<StationEntry> _stations = [];
    public ObservableCollection<StationRow> Rows { get; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Heading), nameof(InFolder))] private PlaylistFolder? _folder;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Heading), nameof(IsOpen), nameof(IsOverview), nameof(OpenDetail))] private RadioStation? _open;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DeleteLabel))] private bool _confirmDelete;
    public bool IsOpen => Open is not null;
    public bool IsOverview => Open is null;
    public bool InFolder => Folder is not null;
    public string Heading => Open?.Name ?? Folder?.Name ?? Loc.T("Page." + Title);
    public string OpenDetail => Open is { } s ? string.Join(" · ", new[] { s.Genre, FolderName(s) }.Where(x => !string.IsNullOrEmpty(x))) : "";
    public string DeleteLabel => Loc.T(ConfirmDelete ? "Common.Sure" : "Common.Delete");
    // The item sheet (ShellViewModel opens Home's) for the open station.
    public event Action<HomeItem>? PlayRequested;
    // A note for the shell (saved, imported).
    public event Action<string>? Notified;

    private string FolderName(RadioStation station) =>
        _stations.FirstOrDefault(e => e.Station.ProviderItemId == station.ProviderItemId)?.Folder is { } id
            ? _folders.FirstOrDefault(f => f.Id == id)?.Name ?? "" : "";

    public Task LoadAsync() => _read(ReloadAsync);
    private async Task ReloadAsync(MultiroomClient api, CancellationToken ct)
    {
        _stations = await api.StationsAsync(ct);
        try { _folders = await api.StationFoldersAsync(ct); } catch (ApiException) { _folders = []; }
        if (Folder is { } f) Folder = _folders.FirstOrDefault(x => x.Id == f.Id);
        if (Open is { } s) Open = _stations.FirstOrDefault(e => e.Station.ProviderItemId == s.ProviderItemId)?.Station;
        BuildRows();
    }
    private void BuildRows()
    {
        Rows.Clear();
        var here = Folder?.Id;
        foreach (var f in _folders.Where(f => f.Parent == here).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var count = _stations.Count(s => s.Folder == f.Id) + _folders.Count(x => x.Parent == f.Id);
            Rows.Add(new(f.Name, PlaylistsViewModel.ItemCount(count), f.Id));
        }
        foreach (var e in _stations.Where(s => s.Folder == here).OrderBy(s => s.Station.Name, StringComparer.CurrentCultureIgnoreCase))
            Rows.Add(new(e.Station.Name, e.Station.Genre ?? Loc.T("Kind.Station"), Station: e.Station));
    }
    public void Reset() { _folders = []; _stations = []; Rows.Clear(); Folder = null; Open = null; StationDialog = ImportDialog = NameDialog = MoveDialog = false; }
    // Back: a popup closes, then the open station, then the folder; false at the top.
    public bool Back()
    {
        if (StationDialog || ImportDialog || NameDialog || MoveDialog) { StationDialog = ImportDialog = NameDialog = MoveDialog = false; return true; }
        if (Open is not null) { Open = null; ConfirmDelete = false; return true; }
        if (Folder is { } f) { Folder = _folders.FirstOrDefault(x => x.Id == f.Parent); ConfirmDelete = false; BuildRows(); return true; }
        return false;
    }

    // A tap: a folder opens in place, a station as its page.
    [RelayCommand] private void OpenRow(StationRow row)
    {
        ConfirmDelete = false;
        if (row.Station is not { } station) { Folder = _folders.FirstOrDefault(f => f.Id == row.FolderId); BuildRows(); return; }
        Open = station;
        var entry = EntryOf(station);
        (EditName, EditGenre, EditHomepage, EditStreamUrl, EditLogo) =
            (station.Name, station.Genre ?? "", station.Homepage?.ToString() ?? "", entry?.StreamUrl ?? "", entry?.Logo ?? "");
    }
    // A long press on a station's row: its play sheet; false for a folder.
    public bool PlayRow(StationRow row)
    {
        if (row.Station is not { } station || HomeItem.Of(station) is not { } item) return false;
        PlayRequested?.Invoke(item);
        return true;
    }
    private StationEntry? EntryOf(RadioStation station) => _stations.FirstOrDefault(e => e.Station.ProviderItemId == station.ProviderItemId);
    [RelayCommand] private void Play() { if (Open is { } s && HomeItem.Of(s) is { } item) PlayRequested?.Invoke(item); }

    // The open station's fields. The stream URL is shown without a login (the server keeps that): unchanged, it is not
    // sent, so the login stays.
    [ObservableProperty] private string _editName = "";
    [ObservableProperty] private string _editGenre = "";
    [ObservableProperty] private string _editHomepage = "";
    [ObservableProperty] private string _editStreamUrl = "";
    [ObservableProperty] private string _editLogo = "";
    [RelayCommand] private Task Save()
    {
        if (Open is not { } s) return Task.CompletedTask;
        var name = EditName.Trim();
        if (name.Length == 0) return execute((_, _) => throw new ArgumentException(Loc.T("Common.EnterName")));
        var genre = EditGenre.Trim();
        var homepage = EditHomepage.Trim();
        var entry = EntryOf(s);
        var fields = new StationFields(
            name == s.Name ? null : name,
            Changed(EditStreamUrl, entry?.StreamUrl),
            homepage.Length == 0 || homepage == s.Homepage?.ToString() ? null : homepage,
            genre == (s.Genre ?? "") ? null : genre,
            Changed(EditLogo, entry?.Logo));
        if (fields == new StationFields()) return Task.CompletedTask;
        return execute(async (api, ct) =>
        {
            await api.PatchStationAsync(s.ProviderItemId, fields, ct);
            Notified?.Invoke(Loc.T("Stations.Saved"));
            await ReloadAsync(api, ct);
        });
    }
    // Said as the shell says a refusal (the view's file picker).
    public Task ReportError(string message) => execute((_, _) => throw new ArgumentException(message));
    // A URL typed that differs from the server's; an emptied one keeps it (the server cannot clear it).
    private static string? Changed(string text, string? was) => Given(text) is { } t && t != was ? t : null;
    private static string? Given(string text) => text.Trim() is { Length: > 0 } t ? t : null;

    [RelayCommand] private Task Delete()
    {
        if (!ConfirmDelete) { ConfirmDelete = true; return Task.CompletedTask; }
        ConfirmDelete = false;
        // What was open when it was pressed: another may be by the time the request's turn comes.
        var (open, folder) = (Open, Folder);
        return execute(async (api, ct) =>
        {
            if (open is { } s) { await api.DeleteStationAsync(s.ProviderItemId, ct); if (Open?.ProviderItemId == s.ProviderItemId) Open = null; }
            else if (folder is { } f) { await api.DeleteStationFolderAsync(f.Id, ct); if (Folder?.Id == f.Id) Folder = _folders.FirstOrDefault(x => x.Id == f.Parent); }
            await ReloadAsync(api, ct);
        });
    }

    // A new station here, asked in a popup; it stays open with what was typed when the server refuses.
    [ObservableProperty] private bool _stationDialog;
    [ObservableProperty] private string _newName = "";
    [ObservableProperty] private string _newStreamUrl = "";
    [ObservableProperty] private string _newHomepage = "";
    [ObservableProperty] private string _newGenre = "";
    [ObservableProperty] private string _newLogo = "";
    [RelayCommand] private void AskStation()
    {
        NewName = NewStreamUrl = NewHomepage = NewGenre = NewLogo = "";
        StationDialog = true;
    }
    [RelayCommand] private void CancelStation() => StationDialog = false;
    [RelayCommand] private Task AddStation()
    {
        var fields = new StationFields(Given(NewName), Given(NewStreamUrl), Given(NewHomepage), Given(NewGenre), Given(NewLogo));
        if (fields.Name is null || fields.StreamUrl is null) return execute((_, _) => throw new ArgumentException(Loc.T("Stations.EnterNameAndUrl")));
        var here = Folder?.Id ?? 0;
        return execute(async (api, ct) =>
        {
            await api.AddStationAsync(fields, here, ct);
            StationDialog = false;
            Notified?.Invoke(Loc.T("Stations.Added"));
            await ReloadAsync(api, ct);
        });
    }

    // Stations from an M3U or PLS file's text, pasted or read from a file picked (the view's), into this folder.
    [ObservableProperty] private bool _importDialog;
    [ObservableProperty] private string _importText = "";
    [RelayCommand] private void AskImport() { ImportText = ""; ImportDialog = true; }
    [RelayCommand] private void CancelImport() => ImportDialog = false;
    [RelayCommand] private Task Import()
    {
        var text = ImportText;
        if (text.Trim().Length == 0) return execute((_, _) => throw new ArgumentException(Loc.T("Stations.PasteFile")));
        var here = Folder?.Id ?? 0;
        return execute(async (api, ct) =>
        {
            var added = await api.ImportStationsAsync(text, here, ct);
            ImportDialog = false;
            Notified?.Invoke(added.Count == 1 ? Loc.T("Stations.OneImported") : Loc.T("Stations.Imported", added.Count));
            await ReloadAsync(api, ct);
        });
    }

    // A name asked in a popup: a new folder here, or the folder's new name.
    [ObservableProperty] private bool _nameDialog;
    [ObservableProperty] private string _nameTitle = "";
    [ObservableProperty] private string _nameText = "";
    private bool _renaming;
    [RelayCommand] private void AskName(string what)
    {
        _renaming = what == "rename";
        (NameTitle, NameText) = _renaming ? (Loc.T("Common.RenameTheFolder"), Folder?.Name ?? "") : (Loc.T("Common.NewFolder"), "");
        NameDialog = true;
    }
    [RelayCommand] private void CancelName() => NameDialog = false;
    [RelayCommand] private Task SaveName()
    {
        var name = NameText.Trim();
        if (name.Length == 0) return execute((_, _) => throw new ArgumentException(Loc.T("Common.EnterName")));
        NameDialog = false;
        var (renaming, here) = (_renaming, Folder);
        return execute(async (api, ct) =>
        {
            if (!renaming) await api.CreateStationFolderAsync(name, here?.Id, ct);
            else if (here is { } folder) await api.RenameStationFolderAsync(folder.Id, name, ct);
            await ReloadAsync(api, ct);
        });
    }

    // The open station moved into a folder (or the top), picked in a popup.
    [ObservableProperty] private bool _moveDialog;
    [ObservableProperty] private IReadOnlyList<StationRow> _folderChoices = [];
    [RelayCommand] private void AskMove()
    {
        FolderChoices = [new(Loc.T("Common.Top"), ""), .. _folders.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Select(f => new StationRow(f.Name, "", f.Id))];
        MoveDialog = true;
    }
    [RelayCommand] private void CancelMove() => MoveDialog = false;
    [RelayCommand] private Task MoveTo(StationRow folder)
    {
        MoveDialog = false;
        return Open is not { } s ? Task.CompletedTask : execute(async (api, ct) =>
        {
            await api.MoveStationToFolderAsync(s.ProviderItemId, folder.FolderId, ct);
            Notified?.Invoke(Loc.T("Common.MovedTo", folder.Name));
            await ReloadAsync(api, ct);
        });
    }
}
