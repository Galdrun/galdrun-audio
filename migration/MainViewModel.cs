using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Galdrun.Migration;

// One song, station or album as Raumfeld has it, and what was found for it in Galdrun.
public sealed partial class Song(Item item) : ObservableObject
{
    public Item Item { get; } = item;

    public string Subtitle => string.Join(" · ", new[] { Item.Artist, Item.Album }.Where(t => !string.IsNullOrEmpty(t)));

    // As the app's search names them.
    public string Source => Item.Source switch { "My Music" => "Local", "RadioTime" => "Radio", var source => source };

    public MediaItem? Found { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Missing))]
    private string? _note;

    public bool Missing => Found is null;

    public void Set((MediaItem? Found, string? Note) result) => (Found, Note) = result;
}

// A playlist, one favourite, or all that was last played, to copy or not.
public sealed partial class Row(string name, bool favorite, int count, IReadOnlyList<Item> items, bool plays = false) : ObservableObject
{
    public string Name { get; } = name;
    public bool Favorite { get; } = favorite;
    public bool Plays { get; } = plays;
    // What Raumfeld says it holds: more than Songs when it no longer finds some of them.
    public int Count { get; } = Math.Max(count, items.Count);
    public IReadOnlyList<Song> Songs { get; } = [.. items.Select(i => new Song(i))];
    public List<MediaItem> Found => [.. Songs.Select(s => s.Found).OfType<MediaItem>()];

    [ObservableProperty] private bool _selected;
    [ObservableProperty] private bool _canSelect;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _detail = "";

    // Of Plays: how many of the newest to copy; null is all.
    [ObservableProperty] private decimal? _limit;

    public List<MediaItem> Newest => [.. Found.DistinctBy(Importer.Key)
        .Take(Limit is { } limit ? (int)limit : int.MaxValue)];

    // Not to be copied (any more), and why.
    public void Close(string status, string detail = "") => (Selected, CanSelect, Status, Detail) = (false, false, status, detail);
}

// A heading over rows; its box ticks all of them.
public sealed partial class Section : ObservableObject
{
    private readonly List<Row> _rows;

    public Section(string title, bool preselected, IEnumerable<Row> rows)
    {
        (Title, Preselected, _rows) = (title, preselected, [.. rows]);
        foreach (var row in _rows)
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(Row.Selected) or nameof(Row.CanSelect))
                {
                    OnPropertyChanged(nameof(All));
                    OnPropertyChanged(nameof(CanSelect));
                }
            };
    }

    public string Title { get; }
    public bool Preselected { get; }
    public IReadOnlyList<Row> Rows => _rows;
    public bool CanSelect => _rows.Any(r => r.CanSelect);

    public bool? All
    {
        get => _rows.Where(r => r.CanSelect).Select(r => r.Selected).Distinct().ToList() switch
        {
            [var same] => same,
            [] => false,
            _ => null,
        };
        set
        {
            foreach (var row in _rows.Where(r => r.CanSelect))
                row.Selected = value == true;
        }
    }
}

// The one window: both systems, what Raumfeld has, and the copying.
public sealed partial class MainViewModel : ObservableObject
{
    private List<Section> _sections = [];
    private CancellationTokenSource _running = new();
    private Task _run = Task.CompletedTask;
    private Export? _export;
    private bool _fromFile;
    private MultiroomClient? _server;
    private Importer? _importer;

    public ObservableCollection<object> Rows { get; } = []; // Section and Row

    [ObservableProperty] private string _raumfeldAddress = "";
    [ObservableProperty] private string _serverAddress = "";
    [ObservableProperty] private string _token = "";
    [ObservableProperty] private bool _showAddresses;
    [ObservableProperty] private string _raumfeldState = "";
    [ObservableProperty] private string _serverState = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _hasExport;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private double _progressMax = 1;
    [ObservableProperty] private bool _searching;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand))]
    private bool _busy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    private bool _copying;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentRow))]
    private object? _current;

    public Row? CurrentRow => Current as Row;

    private List<Row> Chosen => [.. _sections.SelectMany(s => s.Rows).Where(r => r.Selected && r.CanSelect)];

    public string CopyText
    {
        get
        {
            var chosen = Chosen;
            var favorites = chosen.Count(r => r.Favorite);
            var plays = chosen.Find(r => r.Plays);
            var playlists = Counted(chosen.Count(r => r is { Favorite: false, Plays: false }), "playlist");
            return plays is null ? $"Copy {playlists} and {Counted(favorites, "favourite")}"
                : $"Copy {playlists}, {Counted(favorites, "favourite")} and {plays.Newest.Count} last played";
        }
    }

    public void Stop()
    {
        _running.Cancel();
        _server?.Dispose();
    }

    [RelayCommand]
    private void ToggleAddresses() => ShowAddresses = !ShowAddresses;

    private bool CanConnect => !Copying;

    // Both systems, then what one has in the other. Pressed again, it starts over.
    [RelayCommand(CanExecute = nameof(CanConnect), AllowConcurrentExecutions = true)]
    private Task ConnectAsync()
    {
        _fromFile = false;
        return RestartAsync();
    }

    public async Task OpenAsync(string name, Func<Task<Stream>> open)
    {
        try
        {
            await using var file = await open();
            _export = await Export.ReadAsync(file);
            _fromFile = true;
            RaumfeldState = $"From the file {name}";
        }
        catch (Exception e) when (IsExpected(e))
        {
            Status = $"{name} cannot be read: {Message(e)}";
            return;
        }
        await RestartAsync();
    }

    public async Task SaveAsync(string name, Func<Task<Stream>> open)
    {
        if (_export is not { } export)
            return;
        try
        {
            await using var file = await open();
            file.SetLength(0);
            await export.WriteAsync(file);
            Status = $"Saved to {name}.";
        }
        catch (Exception e) when (IsExpected(e))
        {
            Status = $"{name} cannot be written: {Message(e)}";
        }
    }

    private async Task RestartAsync()
    {
        _running.Cancel();
        var running = _running = new CancellationTokenSource();
        await _run; // ends at once, and never fails
        if (running.IsCancellationRequested)
            return; // pressed once more meanwhile
        await (_run = RunAsync(running.Token));
    }

    private async Task RunAsync(CancellationToken ct)
    {
        (Busy, Searching, Status) = (true, true, "Looking for both systems…");
        _importer = null;
        try
        {
            if (!_fromFile)
            {
                (_export, HasExport) = (null, false);
                ShowRows();
            }
            var server = FindServerAsync(ct);
            await Task.WhenAll(_fromFile ? Task.CompletedTask : ReadRaumfeldAsync(ct), server);
            ct.ThrowIfCancellationRequested();
            HasExport = _export is not null;
            ShowRows();
            Searching = false;
            if (_export is null || _server is null)
            {
                ShowAddresses = true;
                Status = _export is null ? "Raumfeld was not found." : "Galdrun was not found. You can still save to a file.";
                return;
            }
            await LookUpAsync(new Importer(_server, ct), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) when (IsExpected(e))
        {
            Status = $"Error: {Message(e)}";
        }
        finally
        {
            (Busy, Searching) = (false, false);
        }
    }

    private async Task ReadRaumfeldAsync(CancellationToken ct)
    {
        try
        {
            RaumfeldState = "Searching…";
            using var raumfeld = await Raumfeld.FindAsync(Entered(RaumfeldAddress), ct);
            RaumfeldState = $"Reading {raumfeld.Address.Host}…";
            _export = await raumfeld.ExportAsync(ct);
            RaumfeldState = $"Found at {raumfeld.Address.Host}";
        }
        catch (Exception e) when (!ct.IsCancellationRequested && IsExpected(e))
        {
            RaumfeldState = Message(e);
        }
    }

    // The one named, else the one on this PC, else the one on the network.
    private async Task FindServerAsync(CancellationToken ct)
    {
        _server?.Dispose();
        _server = null;
        try
        {
            ServerState = "Searching…";
            var address = Entered(ServerAddress);
            if (address is null)
            {
                _server = await OpenServerAsync("http://127.0.0.1:4725", TimeSpan.FromSeconds(3), ct);
                if (_server is null)
                {
                    var found = new List<DiscoveredServer>();
                    await foreach (var one in ServerDiscovery.BrowseAsync(TimeSpan.FromSeconds(5), ct))
                        found.Add(one);
                    address = found switch
                    {
                        [var only] => only.BaseUri.ToString(),
                        [] => throw new MigrationException("Not found. Is the server running?"),
                        _ => throw new MigrationException("Several found; enter the address of one: " +
                            string.Join(", ", found.Select(s => $"{s.Name} {s.BaseUri}"))),
                    };
                }
            }
            _server ??= await OpenServerAsync(address!, TimeSpan.FromSeconds(10), ct)
                ?? throw new MigrationException($"{address} does not answer");
            ServerState = $"Found at {_server.BaseUri.Authority}";
        }
        catch (Exception e) when (!ct.IsCancellationRequested && IsExpected(e))
        {
            ServerState = Message(e);
        }
    }

    // Null when nothing answers there.
    private async Task<MultiroomClient?> OpenServerAsync(string address, TimeSpan wait, CancellationToken ct)
    {
        var client = new MultiroomClient(address, Entered(Token));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(wait);
        try
        {
            await client.StatusAsync(timeout.Token);
            return client;
        }
        catch (Exception e)
        {
            client.Dispose();
            if (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException)
                return null;
            throw;
        }
    }

    private void ShowRows()
    {
        Rows.Clear();
        _sections = [];
        if (_export is { } export)
        {
            var playlists = export.Playlists.Where(p => p.Count > 0 || p.Items.Count > 0).ToList();
            IEnumerable<Row> Lists(bool imported) => playlists.Where(p => p.Imported == imported)
                .Select(p => new Row(p.Name, false, p.Count, p.Items));
            _sections =
            [
                new Section("Playlists", true, Lists(false)),
                new Section("Favourites", true, export.Favorites.Select(f =>
                    new Row(f.Artist is null ? f.Title : $"{f.Artist} – {f.Title}", true, 1, [f]))),
                new Section("Last played", true, export.LastPlayed is { Count: > 0 } played
                    ? [new Row("Last played", false, played.Count, played, plays: true)] : []),
                new Section("Playlist files among the music (.m3u)", false, Lists(true)),
            ];
            foreach (var section in _sections.Where(s => s.Rows.Count > 0))
            {
                Rows.Add(section);
                foreach (var row in section.Rows)
                {
                    row.Status = row.Favorite ? "" : Counted(row.Count, row.Plays ? "entry" : "song");
                    row.PropertyChanged += OnRowChanged;
                    Rows.Add(row);
                }
            }
        }
        ChosenChanged();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Row.Selected) or nameof(Row.CanSelect) or nameof(Row.Limit))
            ChosenChanged();
    }

    private void ChosenChanged()
    {
        OnPropertyChanged(nameof(CopyText));
        CopyCommand.NotifyCanExecuteChanged();
    }

    private async Task LookUpAsync(Importer importer, CancellationToken ct)
    {
        Status = "Looking the songs up in Galdrun…";
        (Progress, ProgressMax) = (0, Math.Max(1, _sections.Sum(s => s.Rows.Sum(r => r.Songs.Count))));
        await importer.RefreshAsync();
        var copied = _export!.Playlists.Where(p => p.Items.Count > 0).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var section in _sections)
        {
            foreach (var row in section.Rows)
            {
                if (row.Songs is [{ Item.Kind: ItemKind.Playlist }] && row.Favorite)
                {
                    row.Close("Not possible", "A playlist cannot be a favourite in Galdrun. It is copied as a playlist.");
                    Progress++;
                    continue;
                }
                foreach (var song in row.Songs)
                {
                    song.Set(await (row.Plays ? importer.FindPlayAsync(song.Item, copied) : importer.FindAsync(song.Item)));
                    ct.ThrowIfCancellationRequested();
                    Progress++;
                }
                Offer(row, section.Preselected, importer);
            }
        }
        _importer = importer;
        var empty = _export!.Playlists.Count(p => p.Count == 0 && p.Items.Count == 0);
        Status = "Choose what to copy." + (empty > 0 ? $" {Counted(empty, "empty playlist")} not shown." : "");
    }

    private static void Offer(Row row, bool preselected, Importer importer)
    {
        var found = row.Found;
        var gone = row.Count - row.Songs.Count;
        var detail = gone > 0 ? $"{gone} of its {row.Count} songs no longer exist in Raumfeld." : "";
        if (row is { Favorite: false, Plays: false } && importer.HasPlaylist(row.Name))
            row.Close("Already in Galdrun", "Galdrun has a playlist of this name. It is left as it is.");
        else if (found.Count == 0)
            row.Close("Not found", detail);
        else if (row.Favorite && importer.HasFavorite(found[0]))
            row.Close("Already in Galdrun");
        else
        {
            row.Status = row.Favorite ? "Found" : $"{found.Count} of {row.Count} found";
            row.Detail = detail;
            row.CanSelect = true;
            row.Selected = preselected;
        }
    }

    private bool CanCopy => !Busy && _importer is not null && Chosen.Count > 0;

    [RelayCommand(CanExecute = nameof(CanCopy))]
    private async Task CopyAsync()
    {
        var importer = _importer!;
        // Raumfeld lists the newest favourite first, Galdrun by when they were added.
        var chosen = Chosen;
        // Last played comes last: it names playlists that may be copied now.
        List<Row> rows = [.. chosen.Where(r => r is { Favorite: false, Plays: false }), .. chosen.Where(r => r.Favorite).Reverse(), .. chosen.Where(r => r.Plays)];
        (Copying, Busy, Progress, ProgressMax) = (true, true, 0, rows.Count);
        var (copied, failed) = (0, 0);
        try
        {
            await importer.RefreshAsync(); // it may have changed since they were looked up
            foreach (var row in rows)
            {
                Status = $"Copying {row.Name}…";
                try
                {
                    var found = row.Found;
                    if (row.Plays)
                    {
                        var newest = row.Newest;
                        var (taken, added) = await importer.AddPlaysAsync(newest);
                        // Left open: more of them can be copied after.
                        row.Status = $"{added} copied" + (taken > added ? $", {taken - added} already in Galdrun" : "") +
                            (newest.Count > taken ? $", {Counted(newest.Count - taken, "playlist")} not copied to Galdrun" : "");
                        row.Selected = false;
                        copied++;
                    }
                    else if (row.Favorite ? importer.HasFavorite(found[0]) : importer.HasPlaylist(row.Name))
                    {
                        row.Close("Already in Galdrun");
                    }
                    else
                    {
                        await (row.Favorite ? importer.AddFavoriteAsync(found[0]) : importer.AddPlaylistAsync(row.Name, found));
                        row.Close("Copied");
                        copied++;
                    }
                }
                catch (Exception e) when (IsExpected(e))
                {
                    (row.Status, row.Detail) = ("Failed", Message(e));
                    failed++;
                }
                Progress++;
            }
            Status = $"{copied} copied." + (failed > 0 ? $" {failed} failed: select one to see why, or try again." : "");
        }
        catch (Exception e) when (IsExpected(e))
        {
            Status = $"Nothing copied: {Message(e)}";
        }
        finally
        {
            (Copying, Busy) = (false, false);
        }
    }

    private static string Counted(int count, string noun) => count == 1 ? $"1 {noun}"
        : noun.EndsWith('y') ? $"{count} {noun[..^1]}ies" : $"{count} {noun}s";

    private static string? Entered(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static bool IsExpected(Exception e) => e is MigrationException or ApiException or HttpRequestException or IOException or
        JsonException or OperationCanceledException or ArgumentException or UriFormatException or UnauthorizedAccessException or
        System.Xml.XmlException or System.Net.Sockets.SocketException;

    private static string Message(Exception e) => e switch
    {
        ApiException { ServerMessage: { Length: > 0 } said } => said,
        OperationCanceledException => "no answer in time",
        _ => e.Message,
    };
}
