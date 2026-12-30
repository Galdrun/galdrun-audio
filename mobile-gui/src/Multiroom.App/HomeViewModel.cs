using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// One cover as a home shelf shows it: artwork, title, subtitle, what it is
// (its badge), why it is proposed, and what queues it. Start is the track of
// Items' tracks to play first (a track picked from an album's or artist's list).
public sealed record HomeItem(string Title, string Subtitle, string? Artwork, AddItems Items, MediaItem Media, string? Reason = null,
    Track? Start = null, IReadOnlyList<HomeItem>? Parts = null)
{
    // A whole list of one kind (a "See all" tab's tracks or albums), queued as its parts: tracks in one go,
    // anything else one part after another. It is never liked or saved itself.
    public static HomeItem? Whole(string title, string subtitle, IReadOnlyList<HomeItem> parts) => parts.Count == 0 ? null
        : new(title, subtitle, parts[0].Artwork, parts.All(p => p.Media is Track) ? new(Tracks: parts.Select(p => (Track)p.Media).ToArray()) : parts[0].Items,
            parts[0].Media, Parts: parts);
    // What one queue request each adds, in order.
    public IReadOnlyList<AddItems> Batches => Parts is null || Items.Tracks is not null ? [Items] : Parts.Select(p => p.Items).ToArray();
    // A track of a list: the whole list queued, the track played first.
    public static HomeItem InList(Track track, IReadOnlyList<Track> list) => Of(track)! with { Items = new(Tracks: list), Start = track };
    // The badge when Media does not say it (a playlist or mix opened in Browse, played as its node).
    public string? KindName { get; init; }
    public string Kind => KindName ?? (Parts is not null ? Media switch { Track => "Tracks", Album => "Albums", _ => "" } : Media switch
    {
        Track => "Track", RadioStation => "Radio", Album => "Album", Artist => "Artist", MediaGroup or Audiobook => "Book", PlaylistRef => "Playlist", _ => ""
    });

    // An album favourite opens and queues as its node, as a liked album does.
    public static HomeItem From(Favorite favorite) => favorite.Item is Album album ? Of(album)! : new(favorite.Title, favorite.Item switch
    {
        Track track => track.Artist ?? track.Album ?? "",
        RadioStation station => station.Genre ?? Loc.T("Kind.Station"),
        MediaGroup group => group.Artist ?? Loc.T("Kind.Book"),
        _ => ""
    }, favorite.Item.ArtworkId, new(Favorite: favorite.Id), favorite.Item);

    // A song liked off the radio plays as the track it was found as; until
    // one is found it has nothing to play.
    public static HomeItem? From(LikedItem like) => like.Found is { } found ? Of(found.Track)
        : like.Item is Track { ProviderId: "radio-metadata" } ? null : Of(like.Item);

    public static HomeItem? From(ProposalItem proposal) => Of(proposal.Item, proposal.Reason);

    // Null for a kind this app does not know to play.
    public static HomeItem? From(PlayedItem played, string zone) => Of(played.Item) is { } item ? item with
    { Subtitle = string.Join(" · ", new[] { played.Item is Track t ? t.Artist : item.Subtitle, zone }.Where(s => !string.IsNullOrEmpty(s))) } : null;

    // An album, artist or book is its provider's node, queued whole; a book's
    // reference is "provider:node".
    public static HomeItem? Of(MediaItem item, string? reason = null) => item switch
    {
        Track t => new(t.Title, t.Artist ?? t.Album ?? "", t.ArtworkId, new(Tracks: [t]), t, reason),
        RadioStation s => new(s.Name, s.Genre ?? Loc.T("Kind.Station"), s.ArtworkId, new(Station: s), s, reason),
        Album a => new(a.Title, a.Artist ?? Loc.T("Kind.Album"), a.ArtworkId, new(Node: new(a.ProviderId, a.ProviderItemId)), a, reason),
        Artist a => new(a.Name, Loc.T("Kind.Artist"), a.ArtworkId, new(Node: new(a.ProviderId, a.ProviderItemId)), a, reason),
        Audiobook b when b.Reference.IndexOf(':') is var at and > 0 =>
            new(b.Title, b.Author ?? Loc.T("Kind.Book"), b.ArtworkId, new(Node: new(b.Reference[..at], b.Reference[(at + 1)..])), b, reason),
        PlaylistRef p => new(p.Name, Loc.T("Kind.Playlist"), p.ArtworkId, new(Playlist: p.Id), p, reason),
        MediaNode n => new(n.Title, "", n.ArtworkId, new(Node: new(n.ProviderId, n.ProviderItemId)), n, reason),
        _ => null
    };
}

// The item sheet's action buttons.
[Flags]
public enum SheetActions
{
    None = 0, AddAtEnd = 1, AddNext = 2, PlayNow = 4, PlayInRoom = 8, AddToPlaylist = 16,
    All = AddAtEnd | AddNext | PlayNow | PlayInRoom | AddToPlaylist
}

// A tab over a shelf's "See all": one kind (null: all of them), with how many it holds. Picking another
// tab only moves IsSelected, so the tab buttons stay as they are.
public sealed partial class ShelfTab(string? kind, string label, string count, bool isSelected) : ObservableObject
{
    public string? Kind { get; } = kind;
    public string Label { get; } = label;
    public string Count { get; } = count;
    [ObservableProperty] private bool _isSelected = isSelected;
}

// One shelf: its first covers, and All of them for its "See all" grid.
// Icon is drawn as an outline before its title; Empty says how it fills
// while it has none.
public sealed partial class HomeShelf : ObservableObject
{
    public const int Size = 24;
    // Title and empty are keys of texts (Loc), read in the language when shown.
    public HomeShelf(string title, string icon, string empty, bool tabs = false)
    {
        _title = title; Icon = Geometry.Parse(icon); _empty = empty; _tabbed = tabs;
        Loc.Watch(_relocalize = () => OnPropertyChanged(string.Empty));
        Items.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(ShowEmpty)); OnPropertyChanged(nameof(ShowDummies)); };
    }
    private readonly string _title;
    private readonly Action _relocalize;
    public string Title => Loc.T(_title);
    public Geometry Icon { get; }
    public ObservableCollection<HomeItem> Items { get; } = [];
    [ObservableProperty] private IReadOnlyList<HomeItem> _all = [];
    partial void OnAllChanged(IReadOnlyList<HomeItem> value) => UpdateShown();

    // "See all" of a tabbed shelf (For you) shows one kind, picked by its tabs (Tracks first), or all of it,
    // as the server GUI's For you; tabs only when it holds two kinds or more.
    private static readonly (string Kind, string Label)[] TabKinds = [("Track", "Tracks"), ("Album", "Albums"), ("Artist", "Artists"), ("Book", "Books")];
    private readonly bool _tabbed;
    private string? _pick = "Track";
    public IReadOnlyList<HomeItem> Shown { get; private set; } = [];
    public IReadOnlyList<ShelfTab> Tabs { get; private set; } = [];
    public bool HasTabs => Tabs.Count > 0;
    [RelayCommand] private void ShowKind(string? kind) { _pick = kind; UpdateShown(); }
    // Every item of a tab's kind, for the sheet a long press on the tab opens (tracks and albums only).
    public HomeItem? WholeKind(string? kind) => kind is "Track" or "Album"
        ? HomeItem.Whole(Loc.T(kind == "Track" ? "Home.AllTracks" : "Home.AllAlbums"), $"{Title} · {All.Count(i => i.Kind == kind)}", All.Where(i => i.Kind == kind).ToArray())
        : null;
    private void UpdateShown()
    {
        var kinds = _tabbed ? TabKinds.Select(k => (k.Kind, k.Label, Count: All.Count(i => i.Kind == k.Kind))).Where(k => k.Count > 0).ToArray() : [];
        if (kinds.Length < 2) { if (Tabs.Count > 0) { Tabs = []; OnPropertyChanged(nameof(Tabs)); } Shown = All; }
        else
        {
            var pick = _pick is null || kinds.Any(k => k.Kind == _pick) ? _pick : kinds[0].Kind;
            ShelfTab[] tabs = [new(null, Loc.T("Home.All"), "", pick is null), .. kinds.Select(k => new ShelfTab(k.Kind, Loc.T("Kind." + k.Label), k.Count.ToString(), k.Kind == pick))];
            if (tabs.Select(t => (t.Kind, t.Count)).SequenceEqual(Tabs.Select(t => (t.Kind, t.Count))))
                foreach (var tab in Tabs) tab.IsSelected = tab.Kind == pick;
            else { Tabs = tabs; OnPropertyChanged(nameof(Tabs)); }
            Shown = pick is null ? All : All.Where(i => i.Kind == pick).ToArray();
        }
        OnPropertyChanged(nameof(HasTabs)); OnPropertyChanged(nameof(Shown));
    }
    public bool IsEmpty => Items.Count == 0;
    // Read from the server just now: a spinner by its title, and its "none" text only once the answer is in.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowEmpty), nameof(ShowDummies))] private bool _isLoading;
    public bool ShowEmpty => IsEmpty && !IsLoading;
    // Dummy covers in its place while it is read and has none yet.
    public bool ShowDummies => IsEmpty && IsLoading;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(EmptyText))] private string _empty;
    public string EmptyText => Loc.T(Empty);
    // Hidden when nothing can fill it (For you without an AI and without stored proposals).
    [ObservableProperty] private bool _isShown = true;
    // A refresh keeps every cover that still shows the same, in place: the shelf never blanks and its covers
    // never reload (coming back to Home re-reads it). Records compare their track lists by reference, so those by content.
    public void Set(IEnumerable<HomeItem?> items)
    {
        var all = items.OfType<HomeItem>().Select((item, i) => i < All.Count && Same(All[i], item) ? All[i] : item).ToArray();
        if (!all.SequenceEqual(All, ReferenceEqualityComparer.Instance)) All = all;
        var shown = Math.Min(Size, all.Length);
        for (var i = 0; i < shown; i++)
        {
            if (i >= Items.Count) Items.Add(all[i]);
            else if (!ReferenceEquals(Items[i], all[i])) Items[i] = all[i];
        }
        while (Items.Count > shown) Items.RemoveAt(Items.Count - 1);
    }
    private static bool Same(HomeItem a, HomeItem b) =>
        a with { Items = a.Items with { Tracks = null } } == b with { Items = b.Items with { Tracks = null } }
        && (a.Items.Tracks ?? []).SequenceEqual(b.Items.Tracks ?? []);
}

// The home page's shelves, as the server GUI's: what the AI proposes, the
// favourites, the likes and what was played lately (the household's).
public sealed partial class HomeViewModel : ObservableObject
{
    // Its texts read again in another language (the shell, on a change).
    internal void Relocalize() => OnPropertyChanged(string.Empty);
    private readonly Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute;
    // A change (a queue, a mark): goes on when the page is left, which only ends reads.
    private readonly Func<Func<MultiroomClient, CancellationToken, Task>, Task> keep;
    private readonly Func<string?> zone;
    private readonly Func<string, string> zoneName;
    public HomeViewModel(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute, Func<string?> zone,
        Func<string, string>? zoneName = null, Func<Func<MultiroomClient, CancellationToken, Task>, Task>? keep = null)
    { this.execute = execute; this.keep = keep ?? execute; this.zone = zone; this.zoneName = zoneName ?? (z => z); Shelves = [ForYou, Favourites, Liked, Recent]; }
    public HomeShelf ForYou { get; } = new("Home.ForYou", "M 12,2 L 14.5,9.5 L 22,12 L 14.5,14.5 L 12,22 L 9.5,14.5 L 2,12 L 9.5,9.5 Z",
        "Home.NoProposalsYet", tabs: true);
    public HomeShelf Favourites { get; } = new("Home.Favourites", "M 12,2 L 15,8.6 L 22,9.3 L 16.8,14 L 18.2,21 L 12,17.4 L 5.8,21 L 7.2,14 L 2,9.3 L 9,8.6 Z",
        "Home.FavouritesEmpty");
    public HomeShelf Liked { get; } = new("Home.Liked", "M 12,21 C 12,21 2,14.5 2,8.5 A 5,5 0 0 1 12,6 A 5,5 0 0 1 22,8.5 C 22,14.5 12,21 12,21 Z",
        "Home.LikedEmpty");
    public HomeShelf Recent { get; } = new("Home.LastPlayed", "M 12,2 A 10,10 0 1 1 11.99,2 Z M 12,6 L 12,12 L 16,14",
        "Home.RecentEmpty");
    public IReadOnlyList<HomeShelf> Shelves { get; }
    public event Action? QueueChanged;
    // An album, artist or book opens in Browse; the shell switches there.
    public event Action<NodeReference, string>? OpenRequested;
    // Played in a zone from the sheet; the shell selects that zone.
    public event Action<string>? PlayedIn;
    [ObservableProperty] private bool _isLoading;
    // The shelf whose "See all" grid shows in place of the shelves.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsShelfOpen), nameof(IsForYouOpen))] private HomeShelf? _openShelf;
    public bool IsShelfOpen => OpenShelf is not null;
    public bool IsForYouOpen => OpenShelf == ForYou;
    // For you's "See all" asks the AI for new proposals; its icon turns while a run is under way.
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(RefreshProposalsCommand))] private bool _isProposing;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(RefreshProposalsCommand))] private bool _canPropose;
    private bool CanRefreshProposals() => CanPropose && !IsProposing;
    [RelayCommand(CanExecute = nameof(CanRefreshProposals))]
    private async Task RefreshProposalsAsync()
    {
        IsProposing = true;
        var asked = false;
        await keep(async (api, ct) => { await api.RefreshProposalsAsync(ct); asked = true; });
        // Reading the proposals again shows the run (or stops the icon when it was refused).
        if (asked) await RefreshAsync(); else IsProposing = false;
    }

    // The item sheet: one item's actions, sliding up over the page. Step is "actions",
    // "zones" (Play in a room) or "playlists" (Add to playlist). The item stays while
    // the sheet slides out.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAddToPlaylist))] private HomeItem? _sheetItem;
    [ObservableProperty] private bool _isSheetOpen;
    // Which action buttons the sheet shows; its opener chooses (ShowSheet), all of them by default.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowAddAtEnd), nameof(ShowAddNext), nameof(ShowPlayNow), nameof(ShowPlayInRoom), nameof(CanAddToPlaylist))]
    private SheetActions _sheetActions = SheetActions.All;
    public bool ShowAddAtEnd => SheetActions.HasFlag(SheetActions.AddAtEnd);
    public bool ShowAddNext => SheetActions.HasFlag(SheetActions.AddNext);
    public bool ShowPlayNow => SheetActions.HasFlag(SheetActions.PlayNow);
    public bool ShowPlayInRoom => SheetActions.HasFlag(SheetActions.PlayInRoom);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsActionsStep), nameof(IsZonesStep), nameof(IsPlaylistsStep))] private string _sheetStep = "actions";
    // The sheet item's like and favourite, once read; tracks can be liked, tracks and stations saved.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanLike), nameof(CanFavorite), nameof(IsLiked), nameof(FavoriteSaved))] private ItemStatus? _marks;
    [ObservableProperty] private IReadOnlyList<Playlist> _playlists = [];
    private int _sheetVersion;
    public bool IsActionsStep => SheetStep == "actions";
    public bool IsZonesStep => SheetStep == "zones";
    public bool IsPlaylistsStep => SheetStep == "playlists";
    public bool CanAddToPlaylist => SheetActions.HasFlag(SheetActions.AddToPlaylist) && SheetItem?.Media is Track or Album or RadioStation;
    public bool CanLike => Marks is not null && SheetItem?.Media is Track;
    public bool CanFavorite => Marks is not null && SheetItem?.Media is Track or RadioStation;
    public bool IsLiked => Marks?.Liked == true;
    public bool FavoriteSaved => Marks?.Favorite == true;
    private static object PlayedKey(MediaItem item) => item switch
    {
        Track t => (LikeKind.Track, t.ProviderId, t.ProviderItemId),
        Album a => (LikeKind.Album, a.ProviderId, a.ProviderItemId),
        RadioStation s => (LikeKind.Station, s.ProviderId, s.ProviderItemId),
        _ => item
    };
    private static ItemRef? MarkItem(HomeItem? item) => item?.Parts is not null ? null : item?.Media switch
    {
        Track t => new(LikeKind.Track, t.ProviderId, t.ProviderItemId),
        RadioStation s => new(LikeKind.Station, s.ProviderId, s.ProviderItemId),
        _ => null
    };

    public void Reset()
    {
        _generation++;
        foreach (var shelf in Shelves) { shelf.Set([]); shelf.IsLoading = false; }
        OpenShelf = null; CloseSheet();
        IsLoading = false;
    }

    // Proposals, likes and history are optional: a server without them still shows its favourites.
    private static async Task<T?> Optional<T>(Task<T> read) where T : class
    {
        try { return await read; }
        catch (ApiException) { return null; }
    }

    // Each shelf on its own: it shows as soon as its own answer is in, and one that fails or is slow (favourites
    // timed out once) leaves the others. A later refresh wins over one still on its way.
    private int _generation;
    public Task RefreshAsync() => execute(async (api, ct) =>
    {
        var generation = ++_generation;
        IsLoading = true;
        foreach (var shelf in Shelves) shelf.IsLoading = true;
        async Task Fill<T>(HomeShelf shelf, Task<T> read, Action<T?> show) where T : class
        {
            try
            {
                var answer = await Optional(read);
                if (generation == _generation && !ct.IsCancellationRequested) show(answer);
            }
            finally { if (generation == _generation) shelf.IsLoading = false; }
        }
        try
        {
            await Task.WhenAll(
                Fill(ForYou, api.ProposalsAsync(ct), ShowProposals),
                Fill(Favourites, api.FavoritesAsync(ct), favourites => Favourites.Set((favourites ?? []).Select(HomeItem.From))),
                Fill(Liked, api.LikesAsync(ct), likes => Liked.Set((likes ?? []).OrderByDescending(l => l.Id).Select(HomeItem.From))),
                // Newest first, each once.
                Fill(Recent, api.HistoryAsync(100, ct), history => Recent.Set((history?.Items ?? []).DistinctBy(p => PlayedKey(p.Item))
                    .Select(p => HomeItem.From(p, zoneName(p.Zone))).OfType<HomeItem>())));
        }
        finally { if (generation == _generation) IsLoading = false; }
    });

    // Tracks, albums, artists and books in turn, as the server GUI's "All".
    private void ShowProposals(ProposalsView? view)
    {
        IsProposing = view?.Run?.State == ProposalRunState.Running;
        CanPropose = view?.CanPropose == true;
        ForYou.Empty = view?.Run?.State == ProposalRunState.Running ? "Home.AiChoosing"
            : view?.CanPropose == true ? "Home.NoProposalsYet" : "Home.NoAi";
        IReadOnlyList<ProposalItem>[] lists = view is null ? [] : [view.Tracks, view.Albums, view.Artists, view.Audiobooks];
        var mixed = Enumerable.Range(0, lists.Select(l => l.Count).DefaultIfEmpty().Max())
            .SelectMany(i => lists.Where(l => i < l.Count).Select(l => l[i]));
        ForYou.Set(mixed.Select(HomeItem.From));
        // Nothing to make proposals (no AI): For you shows only while proposals made earlier are kept.
        ForYou.IsShown = CanPropose || !ForYou.IsEmpty;
    }

    [RelayCommand] private void SeeAll(HomeShelf? shelf) => OpenShelf = shelf;
    [RelayCommand] private void CloseShelf() => OpenShelf = null;

    [RelayCommand]
    private Task OpenSheet(HomeItem? item) => ShowSheet(item, SheetActions.All);
    public Task ShowSheet(HomeItem? item, SheetActions actions)
    {
        if (item is null) return Task.CompletedTask;
        var version = ++_sheetVersion;
        SheetItem = item; SheetActions = actions; SheetStep = "actions"; Marks = null; IsSheetOpen = true;
        return MarkItem(item) is { } mark ? ReadMarksAsync(mark, version) : Task.CompletedTask;
    }
    [RelayCommand] public void CloseSheet() { _sheetVersion++; IsSheetOpen = false; }
    [RelayCommand] private void SheetBack() => SheetStep = "actions";
    [RelayCommand] private void ChooseZone() => SheetStep = "zones";
    [RelayCommand]
    private Task ChoosePlaylist()
    {
        SheetStep = "playlists";
        var version = _sheetVersion;
        return execute(async (api, ct) =>
        {
            var playlists = await api.PlaylistsAsync(ct);
            if (version == _sheetVersion) Playlists = playlists;
        });
    }

    private Task ReadMarksAsync(ItemRef mark, int version) => execute(async (api, ct) =>
    {
        var status = (await api.ItemStatusesAsync([mark], ct)).SingleOrDefault();
        if (version == _sheetVersion && status is not null && status.Kind == mark.Kind && status.ProviderId == mark.ProviderId
            && status.ProviderItemId == mark.ProviderItemId) Marks = status;
    });

    [RelayCommand] private Task ToggleLikeAsync() => ChangeMarkAsync(favorite: false);
    [RelayCommand] private Task ToggleFavoriteAsync() => ChangeMarkAsync(favorite: true);
    private async Task ChangeMarkAsync(bool favorite)
    {
        if (!IsSheetOpen || SheetItem is not { } item || Marks is not { } marks || MarkItem(item) is not { } mark) return;
        var version = _sheetVersion;
        await keep(async (api, ct) =>
        {
            if (favorite && marks.Favorite) await api.RemoveFavoriteAsync(marks.FavoriteId!.Value, ct);
            else if (favorite) await api.AddFavoriteAsync(item.Media as Track, item.Media as RadioStation, ct);
            else if (marks.Liked) await api.RemoveLikeAsync(marks.LikeId!.Value, ct);
            else if (item.Media is Track track) await api.AddLikeAsync(track, ct);
        });
        if (version == _sheetVersion) await ReadMarksAsync(mark, version);
        // The Favourites and Liked shelves show the change.
        await RefreshAsync();
    }

    // "Play in room": what plays there stops, its queue is replaced by the sheet's item, which plays; whatever
    // the Play now setting says.
    [RelayCommand]
    private Task PlayInAsync(string? target) => PlayInAsync(target, keepQueue: false);
    // "Play now", in the zone selected now: as the setting says (KeepQueueOnPlayNow).
    [RelayCommand]
    private Task PlayNowAsync() => zone() is { } target ? PlayInAsync(target, KeepQueueOnPlayNow())
        : execute((_, _) => throw new ArgumentException(Loc.T("Common.ChooseZoneToPlay")));
    private Task PlayInAsync(string? target, bool keepQueue)
    {
        var item = SheetItem;
        CloseSheet();
        return keep(async (api, ct) =>
        {
            if (item is null || target is null) return;
            await StartAsync(api, target, item, keepQueue, ct);
            PlayedIn?.Invoke(target);
            QueueChanged?.Invoke();
        });
    }

    // "Play now" (PlayNow): replacing the zone's queue, or put in after what plays when the setting keeps the queue.
    public Func<bool> KeepQueueOnPlayNow { get; set; } = () => false;
    private static async Task StartAsync(MultiroomClient api, string target, HomeItem item, bool keep, CancellationToken ct)
    {
        var batches = item.Batches;
        // Several parts: the rest go in first (each right after what plays, so last first), then the first part
        // before them plays; or the first replaces the queue and plays, and the rest follow at the end.
        if (keep) foreach (var rest in batches.Skip(1).Reverse()) await api.QueueAsync(target, rest with { Next = true }, ct);
        await PlayNow.PlayAsync(api, target, batches[0], keep, item.Start, ct);
        if (!keep) foreach (var rest in batches.Skip(1)) await api.QueueAsync(target, rest, ct);
    }

    [RelayCommand]
    private Task AddToPlaylistAsync(Playlist? playlist)
    {
        var item = SheetItem;
        CloseSheet();
        return keep(async (api, ct) =>
        {
            if (playlist is null) return;
            if (item?.Parts is { } parts)
            {
                if (item.Items.Tracks is { } tracks) await api.AddEntriesAsync(playlist.Id, tracks, ct);
                else foreach (var part in parts)
                    if (part.Items.Node is { } partNode) await api.AddEntriesAsync(playlist.Id, partNode, ct);
            }
            else if (item?.Media is Track track) await api.AddEntriesAsync(playlist.Id, [track], ct);
            else if (item?.Media is RadioStation station) await api.AddEntriesAsync(playlist.Id, station, ct);
            else if (item is { Media: Album, Items.Node: { } node }) await api.AddEntriesAsync(playlist.Id, node, ct);
        });
    }

    [RelayCommand]
    private Task PlayAsync(HomeItem? item) { var selected = zone(); return keep(async (api, ct) =>
    {
        if (item is null) return;
        if (selected is not { } target) throw new ArgumentException(Loc.T("Common.ChooseZoneToPlay"));
        await StartAsync(api, target, item, KeepQueueOnPlayNow(), ct);
        QueueChanged?.Invoke();
    }); }

    [RelayCommand] private void Open(HomeItem? item) { if (item?.Items.Node is { } node) OpenRequested?.Invoke(node, item.Title); }

    // Queues the item at the end of the selected zone's queue, or right after what plays.
    [RelayCommand] private Task QueueAsync(HomeItem? item) => AddAsync(item, next: false);
    [RelayCommand] private Task PlayNextAsync(HomeItem? item) => AddAsync(item, next: true);
    private Task AddAsync(HomeItem? item, bool next)
    {
        CloseSheet();
        var selected = zone();
        return keep(async (api, ct) =>
        {
            if (item is null) return;
            if (selected is not { } target) throw new ArgumentException(Loc.T("Common.ChooseZoneToAdd"));
            // A track picked from a list is added alone; a whole list part after part (last first when each goes next).
            IEnumerable<AddItems> batches = item.Start is { } start ? [new AddItems(Tracks: [start])] : item.Batches;
            foreach (var items in next ? batches.Reverse() : batches) await api.QueueAsync(target, items with { Next = next }, ct);
            QueueChanged?.Invoke();
        });
    }
}
