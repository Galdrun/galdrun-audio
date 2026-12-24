using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// A row of the Playlists page: a folder or a playlist.
public sealed record PlaylistRow(long Id, string Name, string Detail, bool IsFolder);
// An entry of the open playlist, as a queue row: its number, and marked while editing.
public sealed partial class PlaylistEntryRow(PlaylistEntry entry, int number) : ObservableObject
{
    public PlaylistEntry Entry { get; } = entry;
    [ObservableProperty] private int _number = number;
    public string Title => Entry.Title;
    public string Subtitle => Entry.Subtitle;
    public string Length => QueueRow.MediaLength(Entry.Item);
    [ObservableProperty] private bool _marked;
}

// The Playlists page, as the web interface's: folders and playlists as rows (a folder opens in place, back leaves
// it); a playlist opened as the queue is shown: numbered rows moved by their grip, an Edit mode to mark and delete,
// play from the header (the item sheet: now, next, queue, a room), rename, move to a folder and delete by its title.
// New playlists and folders by name. Something to add (PendingMedia: Browse's "Add to playlist") goes to the playlist
// tapped.
public sealed partial class PlaylistsViewModel(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute,
    Func<Func<MultiroomClient, CancellationToken, Task>, Task>? read = null) : ObservableObject
{
    private readonly Func<Func<MultiroomClient, CancellationToken, Task>, Task> _read = read ?? execute;
    // Its texts read again in another language (the shell, on a change).
    internal void Relocalize() => OnPropertyChanged(string.Empty);
    private IReadOnlyList<PlaylistFolder> _folders = [];
    private IReadOnlyList<Playlist> _playlists = [];
    public ObservableCollection<PlaylistRow> Rows { get; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Heading), nameof(InFolder))] private PlaylistFolder? _folder;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Heading), nameof(IsOpen), nameof(IsOverview), nameof(OpenDetail))] private Playlist? _open;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NoEntries))] private IReadOnlyList<PlaylistEntry> _entries = [];
    public ObservableCollection<PlaylistEntryRow> EntryRows { get; } = [];
    partial void OnEntriesChanged(IReadOnlyList<PlaylistEntry> value)
    {
        EntryRows.Clear();
        for (var i = 0; i < value.Count; i++) EntryRows.Add(new(value[i], i + 1));
        OnPropertyChanged(nameof(HasMarked));
    }
    [ObservableProperty] private bool _isEditing;
    public bool HasMarked => EntryRows.Any(r => r.Marked);
    // The item sheet (ShellViewModel opens Home's): the open playlist's from the header's play, an entry's on a tap.
    public event Action<HomeItem>? PlayRequested;
    // A tap on an entry (not in Edit): the same sheet as Search's for it.
    [RelayCommand] private void OpenEntry(PlaylistEntryRow row) { if (HomeItem.Of(row.Entry.Item) is { } item) PlayRequested?.Invoke(item); }
    // Renamed in place, as a client's name on its page: a field with Save and Cancel instead of the title.
    [ObservableProperty] private bool _isRenaming;
    [ObservableProperty] private string _renameText = "";
    [RelayCommand] private void StartRename() { RenameText = Open?.Name ?? ""; IsRenaming = true; }
    [RelayCommand] private void CancelRename() => IsRenaming = false;
    [RelayCommand] private Task SaveRename()
    {
        var name = RenameText.Trim();
        if (Open is not { } p || name.Length == 0) return Task.CompletedTask;
        IsRenaming = false;
        return execute(async (api, ct) => { await api.PatchPlaylistAsync(p.Id, name, null, ct); await ReloadAsync(api, ct); });
    }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsAdding), nameof(AddingNote))] private MediaRow? _pendingMedia;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DeleteLabel))] private bool _confirmDelete;
    public bool IsOpen => Open is not null;
    public bool IsOverview => Open is null;
    public bool InFolder => Folder is not null;
    public bool NoEntries => Entries.Count == 0;
    public bool IsAdding => PendingMedia is not null;
    public string AddingNote => PendingMedia is { } m ? Loc.T("Playlists.AddingNote", m.Title) : "";
    public string Heading => Open?.Name ?? Folder?.Name ?? Loc.T("Page.Playlists");
    public string OpenDetail => Open is { } p ? EntryCount(p.Count) : "";
    public string DeleteLabel => Loc.T(ConfirmDelete ? "Common.Sure" : "Common.Delete");
    internal static string EntryCount(int count) => count == 1 ? Loc.T("Common.OneEntry") : Loc.T("Common.Entries", count);
    internal static string ItemCount(int count) => count == 1 ? Loc.T("Common.OneItem") : Loc.T("Common.Items", count);
    // A note for the shell (added).
    public event Action<string>? Notified;

    public Task LoadAsync() => _read(ReloadAsync);
    private async Task ReloadAsync(MultiroomClient api, CancellationToken ct)
    {
        _playlists = await api.PlaylistsAsync(ct);
        try { _folders = await api.PlaylistFoldersAsync(ct); } catch (ApiException) { _folders = []; }
        if (Folder is { } f) Folder = _folders.FirstOrDefault(x => x.Id == f.Id);
        if (Open is { } p) Open = _playlists.FirstOrDefault(x => x.Id == p.Id);
        BuildRows();
        if (Open is { } open && await api.EntriesAsync(open.Id, ct) is var entries && Open?.Id == open.Id) Entries = entries;
    }
    private void BuildRows()
    {
        Rows.Clear();
        var here = Folder?.Id;
        foreach (var f in _folders.Where(f => f.Parent == here).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var count = _playlists.Count(p => p.Folder == f.Id) + _folders.Count(x => x.Parent == f.Id);
            Rows.Add(new(f.Id, f.Name, ItemCount(count), true));
        }
        foreach (var p in _playlists.Where(p => p.Folder == here).OrderBy(p => p.Position))
            Rows.Add(new(p.Id, p.Name, EntryCount(p.Count), false));
    }
    public void Reset() { _folders = []; _playlists = []; Rows.Clear(); Folder = null; Open = null; Entries = []; PendingMedia = null; }
    // Back: the open playlist closes, then the folder; false at the top.
    public bool Back()
    {
        if (NameDialog || MoveDialog) { NameDialog = MoveDialog = false; return true; }
        if (IsRenaming) { IsRenaming = false; return true; }
        if (IsEditing) { IsEditing = false; return true; }
        if (Open is not null) { Open = null; Entries = []; ConfirmDelete = false; IsRenaming = false; return true; }
        if (Folder is { } f) { Folder = _folders.FirstOrDefault(x => x.Id == f.Parent); BuildRows(); return true; }
        return false;
    }

    [RelayCommand] private Task OpenRow(PlaylistRow row)
    {
        if (row.IsFolder) { Folder = _folders.FirstOrDefault(f => f.Id == row.Id); BuildRows(); return Task.CompletedTask; }
        if (_playlists.FirstOrDefault(p => p.Id == row.Id) is not { } playlist) return Task.CompletedTask;
        if (PendingMedia is { } media) return AddAsync(playlist, media);
        Open = playlist; Entries = []; ConfirmDelete = false;
        return _read(async (api, ct) => { var entries = await api.EntriesAsync(playlist.Id, ct); if (Open?.Id == playlist.Id) Entries = entries; });
    }
    [RelayCommand] private void CancelAdding() => PendingMedia = null;
    private Task AddAsync(Playlist playlist, MediaRow media) => execute(async (api, ct) =>
    {
        if (media.Track is { } track) await api.AddEntriesAsync(playlist.Id, [track], ct);
        else if (media.Station is { } station) await api.AddEntriesAsync(playlist.Id, station, ct);
        else if (media.Node is { } node) await api.AddEntriesAsync(playlist.Id, new NodeReference(node.ProviderId, node.NodeId), ct);
        else return;
        PendingMedia = null;
        Notified?.Invoke(Loc.T("Common.AddedTo", playlist.Name));
        await ReloadAsync(api, ct);
    });

    [RelayCommand] private void Play() { if (Open is { } p) PlayPlaylist(p); }
    // A long press on a playlist's row: its play sheet; false for a folder.
    public bool PlayRow(PlaylistRow row)
    {
        if (row.IsFolder || _playlists.FirstOrDefault(p => p.Id == row.Id) is not { } playlist) return false;
        PlayPlaylist(playlist);
        return true;
    }
    private void PlayPlaylist(Playlist p) => PlayRequested?.Invoke(new HomeItem(p.Name,
        EntryCount(p.Count), null, new AddItems(Playlist: p.Id), new MediaGroup(p.Name)));
    // Edit: rows marked by a check box, then deleted together (one request each: there is no bulk delete).
    [RelayCommand] private void ToggleEdit()
    {
        IsEditing = !IsEditing;
        foreach (var row in EntryRows) row.Marked = false;
        OnPropertyChanged(nameof(HasMarked));
    }
    [RelayCommand] private void MarkAll()
    {
        var all = !EntryRows.All(r => r.Marked);
        foreach (var row in EntryRows) row.Marked = all;
        OnPropertyChanged(nameof(HasMarked));
    }
    public void MarkChanged() => OnPropertyChanged(nameof(HasMarked));
    [RelayCommand] private Task DeleteMarked()
    {
        if (Open is not { } p) return Task.CompletedTask;
        var marked = EntryRows.Where(r => r.Marked).ToList();
        return execute(async (api, ct) =>
        {
            foreach (var row in marked) await api.RemoveEntryAsync(p.Id, row.Entry.Id, ct);
            if (Open?.Id == p.Id) IsEditing = false;
            await ReloadAsync(api, ct);
        });
    }
    // A row dragged by its grip to another place: moved here at once (renumbered), as the queue's row is, so it
    // stays where it was dropped; back where it was when the server refuses.
    public Task MoveEntryAsync(PlaylistEntryRow row, int index) => Open is not { } p ? Task.CompletedTask : execute(async (api, ct) =>
    {
        var from = EntryRows.IndexOf(row);
        if (from < 0 || index == from) return;
        EntryRows.Move(from, index);
        Renumber();
        try { await api.MoveEntryAsync(p.Id, row.Entry.Id, index, ct); }
        catch { if (EntryRows.IndexOf(row) is var at && at >= 0) { EntryRows.Move(at, from); Renumber(); } throw; }
    });
    private void Renumber() { for (var i = 0; i < EntryRows.Count; i++) EntryRows[i].Number = i + 1; }
    [RelayCommand] private Task RemoveEntry(PlaylistEntry entry) => Open is not { } p ? Task.CompletedTask : execute(async (api, ct) =>
    {
        await api.RemoveEntryAsync(p.Id, entry.Id, ct);
        await ReloadAsync(api, ct);
    });
    [RelayCommand] private Task Delete()
    {
        if (!ConfirmDelete) { ConfirmDelete = true; return Task.CompletedTask; }
        ConfirmDelete = false;
        // What was open when it was pressed: another may be by the time the request's turn comes.
        var (open, folder) = (Open, Folder);
        return execute(async (api, ct) =>
        {
            if (open is { } p) { await api.DeletePlaylistAsync(p.Id, ct); if (Open?.Id == p.Id) { Open = null; Entries = []; } }
            else if (folder is { } f) { await api.DeletePlaylistFolderAsync(f.Id, ct); if (Folder?.Id == f.Id) Folder = _folders.FirstOrDefault(x => x.Id == f.Parent); }
            await ReloadAsync(api, ct);
        });
    }

    // A name asked in a popup: a new playlist or folder here, or the open playlist's or the folder's new name.
    [ObservableProperty] private bool _nameDialog;
    [ObservableProperty] private string _nameTitle = "";
    [ObservableProperty] private string _nameText = "";
    private string _naming = "";
    [RelayCommand] private void AskName(string what)
    {
        _naming = what;
        (NameTitle, NameText) = what switch
        {
            "playlist" => (Loc.T("Playlists.NewPlaylist"), ""),
            "folder" => (Loc.T("Common.NewFolder"), ""),
            _ => (Loc.T("Common.RenameTheFolder"), Folder?.Name ?? ""),
        };
        NameDialog = true;
    }
    [RelayCommand] private void CancelName() => NameDialog = false;
    [RelayCommand] private Task SaveName()
    {
        var name = NameText.Trim();
        if (name.Length == 0) return execute((_, _) => throw new ArgumentException(Loc.T("Common.EnterName")));
        NameDialog = false;
        var (naming, here) = (_naming, Folder);
        return execute(async (api, ct) =>
        {
            switch (naming)
            {
                case "playlist":
                    var created = await api.CreatePlaylistAsync(name, ct);
                    if (here is { } f) await api.MovePlaylistToFolderAsync(created.Id, f.Id, ct);
                    break;
                case "folder": await api.CreatePlaylistFolderAsync(name, here?.Id, ct); break;
                default:
                    if (here is { } folder) await api.RenamePlaylistFolderAsync(folder.Id, name, ct);
                    break;
            }
            await ReloadAsync(api, ct);
        });
    }

    // The open playlist moved into a folder (or the top), picked in a popup.
    [ObservableProperty] private bool _moveDialog;
    [ObservableProperty] private IReadOnlyList<PlaylistRow> _folderChoices = [];
    [RelayCommand] private void AskMove()
    {
        FolderChoices = [new(0, Loc.T("Common.Top"), "", true), .. _folders.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).Select(f => new PlaylistRow(f.Id, f.Name, "", true))];
        MoveDialog = true;
    }
    [RelayCommand] private void CancelMove() => MoveDialog = false;
    [RelayCommand] private Task MoveTo(PlaylistRow folder)
    {
        MoveDialog = false;
        return Open is not { } p ? Task.CompletedTask : execute(async (api, ct) =>
        {
            await api.MovePlaylistToFolderAsync(p.Id, folder.Id, ct);
            await ReloadAsync(api, ct);
        });
    }
}
