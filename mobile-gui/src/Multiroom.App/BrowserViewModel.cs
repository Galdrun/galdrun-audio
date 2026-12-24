using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

public sealed partial class BrowserViewModel : ObservableObject
{
    // Its texts read again in another language (the shell, on a change).
    internal void Relocalize() => OnPropertyChanged(string.Empty);
    private readonly Func<Func<MultiroomClient, CancellationToken, Task>, Task> _execute;
    // A change (a queue, a mark): goes on when the page is left, which only ends reads.
    private readonly Func<Func<MultiroomClient, CancellationToken, Task>, Task> _keep;
    private readonly Func<string?> _zone;
    private readonly Func<string, string> _zoneName;
    // The pages above this one, each with where its list was scrolled when it was left.
    private readonly Stack<(string Provider, string? Node, string Title, double Offset)> _history = [];
    // How far the shown page's list is scrolled (BrowserView), kept in the history when another page opens.
    public Func<double> ScrollOffset { get; set; } = () => 0;
    // Back: where the page's list was scrolled, for the view to return to once it has loaded (TakeRestoreOffset).
    private double? _restoreOffset;
    public double? TakeRestoreOffset() { var offset = _restoreOffset; _restoreOffset = null; return offset; }
    private string? _provider;
    private string? _node;
    private int _offset;
    private string? _letter;
    private CancellationTokenSource? _request;
    public event Action? QueueChanged;
    public event Action<string, MediaRow>? CollectionRequested;
    // The play choices (the shell's item sheet) for the album or one of its tracks.
    public event Action<HomeItem>? SheetRequested;
    // The album was liked, unliked, saved or removed as a favourite.
    public event Action? MarksChanged;
    [RelayCommand] private void Collection(string page)
    {
        if (SelectedItem is { } media && (media.Track is not null || (page == "Favourites" && media.Station is not null)))
            CollectionRequested?.Invoke(page, media);
    }
    public BrowserViewModel(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute, Func<string?> zone,
        Func<string, string>? zoneName = null, Func<Func<MultiroomClient, CancellationToken, Task>, Task>? keep = null)
    { _execute = execute; _keep = keep ?? execute; _zone = zone; _zoneName = zoneName ?? (z => z); }
    public ObservableCollection<MediaRow> Items { get; } = [];
    [ObservableProperty] private MediaRow? _selectedItem;
    [ObservableProperty] private string _title = Loc.T("Browser.YourMusic");
    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private string? _sort;
    [ObservableProperty] private IReadOnlyList<string> _sorts = [];
    [ObservableProperty] private IReadOnlyList<BrowseLetter> _letters = [];
    [ObservableProperty] private BrowseLetter? _selectedLetter;
    [ObservableProperty] private bool _filterable;
    [ObservableProperty] private bool _isGrid;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsLoadingMore))] private bool _hasMore;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PageNote))] private string _summary = "";
    [ObservableProperty] private string _notice = "";
    [ObservableProperty] private ArtworkCache? _artwork;
    [ObservableProperty] private MediaRow? _header;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PageNote))] private string _breadcrumb = "";
    // Below a list page's title: the pages above it, then how much it holds.
    public string PageNote => string.Join(" · ", new[] { string.Join(" / ", _history.Reverse().Select(p => p.Title)), Summary }.Where(s => s.Length > 0));
    // The next part of a long list is read: a spinner as the list's last row.
    public bool IsLoadingMore => HasMore && IsLoading;
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsLoading)) base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(IsLoadingMore)));
        if (e.PropertyName is nameof(IsBrowsing) or nameof(Letters) or nameof(Total))
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(CanFastScroll)));
    }

    // A long list with a known total holds all its rows from the start, so it scrolls as one list: a row not read
    // yet is a blank, and the part (Part rows) of a blank the list shows is read then (Show), the last shown first.
    // Dragged, the fast scroller (BrowserView) names the letter of the rows shown, from the server's letters.
    private const int Part = 60;
    private bool _whole;
    private int _generation;
    private readonly HashSet<int> _parts = [];
    private readonly Stack<int> _wanted = [];
    // Parts whose read ended because the page was left; read again when it shows (Resume).
    private readonly HashSet<int> _cut = [];
    private bool _reading;
    [ObservableProperty] private int? _total;
    public bool CanFastScroll => IsBrowsing && Letters.Count > 1 && Total > 60;
    public BrowseLetter? LetterAt(double fraction) => Total is { } total && Letters.Count > 0
        ? Letters.LastOrDefault(l => l.Offset <= fraction * total) ?? Letters[0] : null;
    // The list shows a row (BrowserView): the part of a blank is read.
    public void Show(int index)
    {
        if (_whole && index >= 0 && index < Items.Count) Want(index / Part);
    }
    private void Want(int part)
    {
        if (!_parts.Add(part)) return;
        _wanted.Push(part);
        if (!_reading) _ = ReadPartsAsync(_generation);
    }
    private async Task ReadPartsAsync(int generation)
    {
        _reading = true;
        try
        {
            while (generation == _generation && _wanted.TryPop(out var part))
                await _execute(async (api, ct) =>
                {
                    try
                    {
                        if (_provider is null) return;
                        var page = await api.BrowseAsync(_provider, _node, part * Part, Sort, Filter, null, ct);
                        if (generation == _generation) Fill(part * Part, RowsOf(page));
                    }
                    catch when (generation == _generation)
                    {
                        _parts.Remove(part);
                        if (ct.IsCancellationRequested) _cut.Add(part);
                        throw;
                    }
                });
        }
        finally
        {
            _reading = false;
            if (generation != _generation && _wanted.Count > 0) _ = ReadPartsAsync(_generation);
        }
    }
    // Read rows take their blanks' places; a row showing a blank only gets its item (VirtualListPanel).
    private void Fill(int from, IReadOnlyList<MediaRow> rows)
    {
        var count = Math.Min(rows.Count, Items.Count - from);
        for (var i = 0; i < count; i++) Items[from + i] = rows[i] with { Cache = Artwork };
    }
    private static List<MediaRow> RowsOf(BrowsePage page)
    {
        var rows = page.Nodes.Select(n => MediaRow.From(n) with { Grid = page.Layout == BrowseLayout.Grid }).ToList();
        rows.AddRange(MediaRow.From(page.Items));
        return rows;
    }
    // A list page that plays as a whole (a playlist, a mix): play beside its title gives its play choices, or plays it.
    public bool CanPlayPage => Header?.Playable == true;
    [RelayCommand] private Task PlayPage()
    {
        if (Header is not { } header || RequestActions(header)) return Task.CompletedTask;
        SelectedItem = header; return QueueCommand.ExecuteAsync("now");
    }
    // A tap on a row: a list, album or artist opens; a track or station gives its play choices.
    public void Tap(MediaRow row)
    {
        if (row.Node is not null) OpenRowCommand.Execute(row);
        else RequestActions(row);
    }
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isCompact;
    [ObservableProperty] private bool _optionsExpanded = true;
    public bool HasHeader => Header is not null;
    public bool ShowHeader => HasHeader && !IsCompact && !IsDetail && !IsSectionList;
    public bool ShowCompactHeader => HasHeader && IsCompact && !IsDetail && !IsSectionList;
    // A section's whole list ("More albums" of an artist, a Tidal collection's albums): its title, then its rows as
    // an artist page's (picture, title, subtitle; tracks as an album's), in the server's order.
    [ObservableProperty] private DetailSection? _sectionList;
    public bool IsSectionList => SectionList is not null;
    partial void OnSectionListChanged(DetailSection? value)
    {
        foreach (var name in new[] { nameof(IsSectionList), nameof(IsBrowsing), nameof(ShowHeader), nameof(ShowCompactHeader) })
            OnPropertyChanged(name);
    }

    // An album's page: its cover, its marks and play choices, then its tracks.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanMarkAlbum), nameof(AlbumLiked), nameof(AlbumFavorite))]
    private ItemStatus? _albumMarks;
    [ObservableProperty] private IReadOnlyList<AlbumTrack> _albumTracks = [];
    public Album? Album => Header?.Node is { Kind: BrowseKind.Album } node && AlbumTracks.Count > 0
        ? new Album(node.ProviderId, node.NodeId, node.Title, ArtistOf(node.Subtitle)) { ArtworkId = node.ArtworkId } : null;
    // An album header's subtitle is "artist · year · tracks · length", each part optional: its artist is
    // the first part, unless that is already the year or the track count.
    private static string? ArtistOf(string? subtitle) => subtitle?.Split(" · ")[0] is { Length: > 0 } first
        && !int.TryParse(first, out _) && !first.EndsWith(" track", StringComparison.Ordinal)
        && !first.EndsWith(" tracks", StringComparison.Ordinal) ? first : null;
    public bool IsAlbum => Album is not null;
    // An artist's page, shown as an album's: its picture as the cover, then its sections, the albums first
    // (Tidal lists the top tracks first).
    [ObservableProperty] private IReadOnlyList<DetailSection> _artistSections = [];
    public bool IsArtist => ArtistSections.Count > 0;
    // The artist page's rows (BrowserView): each section's heading, then its rows (as rows, never covers) and its tracks.
    public IReadOnlyList<object> ArtistItems => [.. ArtistSections.SelectMany(section => (section.HasTitle
        ? new object[] { new MediaRow(section.Title, "", IsHeading: true) } : [])
        .Concat(section.Rows.Select(row => row with { Grid = false })).Concat(section.Tracks))];
    public bool IsDetail => IsAlbum || IsArtist;
    // A node opened from Home shows nothing of Browse until it has loaded: an album or artist page would
    // otherwise first show a list page's title, and the shell its header (ShellViewModel.ShowContentHeader).
    [ObservableProperty] private bool _isOpening;
    partial void OnIsOpeningChanged(bool value) => OnPropertyChanged(nameof(IsBrowsing));
    public bool IsBrowsing => _provider is not null && !IsDetail && !IsOpening && !IsSectionList;

    // Browse from the menu: the providers that browse, as Settings' rows; one opened shows its root lists as rows (the
    // same page for every provider), each opened below it as Browse's pages. Back climbs the same way.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSources))] private IReadOnlyList<BrowseSource> _sources = [];
    public bool HasSources => Sources.Count > 0;
    [ObservableProperty] private BrowseSource? _source;
    partial void OnSourceChanged(BrowseSource? value) => NotifyPlace();
    public bool IsSources => _provider is null && Source is null;
    public bool IsSourceRoot => _provider is null && Source is not null;
    private void NotifyPlace()
    {
        foreach (var name in new[] { nameof(IsSources), nameof(IsSourceRoot), nameof(IsBrowsing) }) OnPropertyChanged(name);
    }
    [RelayCommand] private Task OpenSource(BrowseSource? source)
    {
        if (source is null) return Task.CompletedTask;
        Reset(); Source = source; Title = source.Title;
        return source.Lists.Count > 0 ? Task.CompletedTask : OpenProviderAsync(source.Provider);
    }
    [RelayCommand] private Task OpenSourceList(BrowseNode? node) => node is null ? Task.CompletedTask
        : OpenFresh(node.ProviderId, node.NodeId, node.Title);
    public void ShowSources() { Reset(); Source = null; }
    // One step up out of a provider: from its first list to its root, from there to the providers.
    public bool Up()
    {
        if (Source is not { } source) return false;
        if (_provider is not null && source.Lists.Count > 0) { Reset(); Title = source.Title; return true; }
        ShowSources(); return true;
    }
    public string AlbumSummary
    {
        get
        {
            var length = TimeSpan.FromTicks(AlbumTracks.Sum(t => t.Row.Track!.Duration?.Ticks ?? 0));
            var count = AlbumTracks.Count == 1 ? Loc.T("Common.OneTrack") : Loc.T("Common.Tracks", AlbumTracks.Count);
            return length <= TimeSpan.Zero ? count
                : $"{count} · {(length.TotalHours >= 1 ? Loc.T("Common.HoursMinutes", (int)length.TotalHours, length.Minutes) : Loc.T("Common.Minutes", Math.Max(1, (int)Math.Round(length.TotalMinutes))))}";
        }
    }
    public bool CanMarkAlbum => AlbumMarks is not null;
    public bool AlbumLiked => AlbumMarks?.Liked == true;
    public bool AlbumFavorite => AlbumMarks?.Favorite == true;
    private ItemRef? AlbumRef => Album is { } album ? new(LikeKind.Album, album.ProviderId, album.ProviderItemId) : null;
    partial void OnAlbumTracksChanged(IReadOnlyList<AlbumTrack> value)
    {
        foreach (var name in new[] { nameof(Album), nameof(IsAlbum), nameof(IsDetail), nameof(IsBrowsing), nameof(AlbumSummary), nameof(ShowHeader), nameof(ShowCompactHeader), nameof(ShowOptions) })
            OnPropertyChanged(name);
    }
    partial void OnArtistSectionsChanged(IReadOnlyList<DetailSection> value)
    {
        foreach (var name in new[] { nameof(IsArtist), nameof(ArtistItems), nameof(IsDetail), nameof(IsBrowsing), nameof(ShowHeader), nameof(ShowCompactHeader), nameof(ShowOptions) })
            OnPropertyChanged(name);
    }
    public bool HasSorts => Sorts.Count > 0;
    public bool HasLetters => Letters.Count > 0;
    public bool HasOptions => Filterable || HasSorts || HasLetters;
    public bool ShowOptions => HasOptions && !IsDetail;
    public bool HasNotice => Notice.Length > 0;
    public bool CanBack => _history.Count > 0;
    public bool IsEmpty => Items.Count == 0;
    public bool ShowEmpty => IsEmpty && !IsLoading;
    public bool CanOpen => !IsLoading && SelectedItem?.Node is not null && !ReferenceEquals(SelectedItem, Header);
    public bool CanQueue => !IsLoading && SelectedItem?.Playable == true;
    public bool HasSelectionOrNotice => SelectedItem is not null || HasNotice;
    partial void OnSelectedItemChanged(MediaRow? value)
    { OnPropertyChanged(nameof(CanOpen)); OnPropertyChanged(nameof(CanQueue)); OnPropertyChanged(nameof(HasSelectionOrNotice)); }
    partial void OnIsLoadingChanged(bool value) { OnPropertyChanged(nameof(CanOpen)); OnPropertyChanged(nameof(CanQueue)); OnPropertyChanged(nameof(ShowEmpty)); }
    partial void OnHeaderChanged(MediaRow? value)
    {
        foreach (var name in new[] { nameof(HasHeader), nameof(CanPlayPage), nameof(ShowHeader), nameof(ShowCompactHeader), nameof(Album), nameof(IsAlbum), nameof(IsDetail), nameof(IsBrowsing), nameof(ShowOptions) })
            OnPropertyChanged(name);
    }
    partial void OnIsCompactChanged(bool value)
    { OptionsExpanded = !value; OnPropertyChanged(nameof(ShowHeader)); OnPropertyChanged(nameof(ShowCompactHeader)); }
    partial void OnSortsChanged(IReadOnlyList<string> value) { OnPropertyChanged(nameof(HasSorts)); OnPropertyChanged(nameof(HasOptions)); OnPropertyChanged(nameof(ShowOptions)); }
    partial void OnLettersChanged(IReadOnlyList<BrowseLetter> value) { OnPropertyChanged(nameof(HasLetters)); OnPropertyChanged(nameof(HasOptions)); OnPropertyChanged(nameof(ShowOptions)); }
    partial void OnFilterableChanged(bool value) { OnPropertyChanged(nameof(HasOptions)); OnPropertyChanged(nameof(ShowOptions)); }
    partial void OnNoticeChanged(string value) { OnPropertyChanged(nameof(HasNotice)); OnPropertyChanged(nameof(HasSelectionOrNotice)); }
    public void SetWidth(double width) => IsCompact = width < 550;

    public Task OpenProviderAsync(ProviderView provider)
    {
        _history.Clear(); _provider = provider.Id; _node = null; Title = provider.DisplayName ?? provider.Id;
        ResetOptions(); UpdateBreadcrumb(); ClearPage(); NotifyPlace();
        return LoadAsync(false);
    }
    // Opens a node from elsewhere (Home) as a fresh page, without history.
    public Task OpenNodeAsync(NodeReference node, string title) { Source = null; return OpenFresh(node.Provider, node.Id, title); }
    private Task OpenFresh(string provider, string node, string title)
    {
        _history.Clear(); _provider = provider; _node = node; Title = title;
        ResetOptions(); UpdateBreadcrumb(); ClearPage(); IsOpening = true; NotifyPlace();
        return LoadAsync(false);
    }
    private void CancelRequest() => _request?.Cancel();
    // Browse shows again: what leaving it cut off is read again. Left before its list had loaded, it came back empty.
    private bool _unread;
    public void Resume()
    {
        if (_provider is null) return;
        if (_unread) { IsOpening = Items.Count == 0; _ = LoadAsync(false); return; }
        var cut = _cut.ToArray(); _cut.Clear();
        foreach (var part in cut) Want(part);
    }
    public void Cancel() { CancelRequest(); IsLoading = false; IsOpening = false; }
    public void Reset()
    {
        Cancel(); _provider = null; _node = null; _history.Clear(); _offset = 0; ClearPage();
        Title = Loc.T("Browser.YourMusic"); Notice = ""; ResetOptions(); UpdateBreadcrumb(); NotifyPlace();
    }
    // Another page opens empty, never showing the last one (an album, say) while it loads; a refresh keeps it.
    private void ClearPage()
    {
        Items.Clear(); Header = null; SelectedItem = null; HasMore = false; AlbumTracks = []; ArtistSections = []; SectionList = null; AlbumMarks = null;
        Summary = ""; Total = null; NewList(); OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(ShowEmpty));
    }
    // Parts of the last list still to read, or being read, are dropped.
    private void NewList() { _generation++; _whole = false; _parts.Clear(); _wanted.Clear(); _cut.Clear(); }
    private void UpdateBreadcrumb()
    {
        Breadcrumb = string.Join(" / ", _history.Reverse().Select(p => p.Title).Append(Title));
        OnPropertyChanged(nameof(CanBack));
    }
    private void ResetOptions() { Sort = null; Filter = ""; SelectedLetter = null; _letter = null; _offset = 0; _restoreOffset = null; }

    [RelayCommand] private Task OpenAsync() => SelectedItem?.Node is { } node ? Open(node) : Task.CompletedTask;
    // A cover or link of an artist's page opens at a tap.
    [RelayCommand] private Task OpenRow(MediaRow? row) => row?.Node is { } node ? Open(node) : Task.CompletedTask;
    private Task Open(BrowseNode node)
    {
        _history.Push((_provider ?? node.ProviderId, _node, Title, ScrollOffset()));
        _provider = node.ProviderId; _node = node.NodeId; Title = node.Title; ResetOptions();
        // Nothing of Browse shows until the page has loaded (IsOpening), as for a node opened from Home.
        UpdateBreadcrumb(); ClearPage(); IsOpening = true; return LoadAsync(false);
    }
    [RelayCommand] private Task BackAsync()
    {
        if (!_history.TryPop(out var page)) return Task.CompletedTask;
        (_provider, _node, Title, var offset) = page; ResetOptions(); _restoreOffset = offset; UpdateBreadcrumb(); ClearPage(); IsOpening = true; return LoadAsync(false);
    }
    [RelayCommand] private Task ApplyAsync() { _offset = 0; _letter = SelectedLetter?.Letter; return LoadAsync(false); }
    [RelayCommand] private Task MoreAsync() => HasMore && !IsLoading ? LoadAsync(true) : Task.CompletedTask;
    public Task RefreshAsync() { _offset = 0; return LoadAsync(false); }

    private Task LoadAsync(bool append)
    {
        CancelRequest(); _request?.Dispose(); _request = new(); var requestToken = _request.Token;
        if (!append) _unread = true;
        return _execute(async (api, pageToken) =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(requestToken, pageToken);
            var ct = linked.Token;
            IsLoading = true;
            try
            {
            IReadOnlyList<MediaRow> rows;
            {
                if (_provider is null) return;
                var page = await api.BrowseAsync(_provider, _node, append ? _offset : 0, Sort, Filter, append ? null : _letter, ct);
                if (!append && _letter is null) page = await WholeAlbumAsync(api, page, ct);
                ct.ThrowIfCancellationRequested();
                _unread = false;
                var list = RowsOf(page);
                foreach (var section in page.Sections ?? [])
                {
                    list.Add(new MediaRow(section.Title, section.Total is { } n ? $"{n} items" : "", IsHeading: true));
                    list.AddRange(section.Nodes.Select(n => MediaRow.From(n) with { Grid = section.Layout == BrowseLayout.Grid })); list.AddRange(MediaRow.From(section.Items));
                    // "More ..." only when the section shows part of its list.
                    if (section.More is { } more && (section.Total is not { } all || all > section.Nodes.Count + section.Items.Tracks.Count))
                        list.Add(MediaRow.From(more) with { Title = Loc.T("Browser.More", section.Title) });
                }
                rows = list;
                if (!append) NewList();
                Sorts = page.Sorts ?? []; Sort = page.Sort; Letters = page.Letters ?? []; Filterable = page.Filterable;
                IsGrid = page.Layout == BrowseLayout.Grid;
                var count = page.Nodes.Count + page.Items.Tracks.Count + page.Items.Stations.Count;
                var start = append ? _offset : _letter is null ? 0 : Letters.FirstOrDefault(l => l.Letter == _letter)?.Offset ?? 0;
                _offset = start + count;
                // A list page (not an album's, an artist's or a section's) with more rows than read is whole: blanks
                // stand for the rest, the rows read at their place in it.
                _whole = !append && page.Sections is not { Count: > 0 } && page.Total > count
                    && page.Node?.Kind is not (BrowseKind.Album or BrowseKind.Artist or BrowseKind.Section);
                if (_whole)
                {
                    var blank = new MediaRow("", "", Grid: page.Layout == BrowseLayout.Grid);
                    var whole = new MediaRow[page.Total!.Value];
                    Array.Fill(whole, blank);
                    for (var i = 0; i < rows.Count && start + i < whole.Length; i++) whole[start + i] = rows[i];
                    rows = whole;
                    for (var part = (start + Part - 1) / Part; (part + 1) * Part <= start + count; part++) _parts.Add(part);
                }
                HasMore = !_whole && page.Sections is not { Count: > 0 } && count > 0 && (page.Total is { } total ? _offset < total : count >= 60);
                Summary = page.Total is { } known ? $"{known} items" : ""; Total = page.Total;
                Notice = page.Node?.Unplayable ?? "";
                Header = page.Node is { } node ? MediaRow.From(node) with { Cache = Artwork } : null;
            }
            if (!append) { Items.Clear(); SelectedItem = null; }
            var added = rows.Select(row => row with { Cache = Artwork }).ToArray();
            foreach (var row in added) Items.Add(row);
            OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(ShowEmpty));
            var tracks = Items.Select(r => r.Track).OfType<Track>().ToArray();
            AlbumTracks = Header?.Node?.Kind == BrowseKind.Album && Items.Count > 0 && tracks.Length == Items.Count
                ? Items.Select((row, i) => new AlbumTrack(i + 1, row, tracks)).ToArray() : [];
            ArtistSections = Header?.Node is { Kind: BrowseKind.Artist } artist ? DetailSection.Of(Items, artist.Title) : [];
            SectionList = Header?.Node?.Kind != BrowseKind.Section || Items.Count == 0 ? null
                : append && SectionList is { } shown ? shown.Extend(added) : DetailSection.List(Items);
            AlbumMarks = null;
            if (AlbumRef is { } mark)
            {
                // The marks are optional: an album without them still plays.
                try { AlbumMarks = await ReadMarkAsync(api, mark, ct); }
                catch (ApiException) { }
            }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch { _unread = false; throw; } // Refused, not cut off: said once, not asked again on return.
            finally { if (!requestToken.IsCancellationRequested) { IsLoading = false; IsOpening = false; } }
        });
    }

    // An album's or a book's page holds all its tracks: its summary counts them, and a track played plays the rest.
    private async Task<BrowsePage> WholeAlbumAsync(MultiroomClient api, BrowsePage page, CancellationToken ct)
    {
        if (page.Node is not { Kind: BrowseKind.Album } || page.Nodes.Count > 0 || page.Sections is { Count: > 0 }) return page;
        var (provider, node, sort, filter) = (_provider!, _node, Sort, Filter);
        var tracks = page.Items.Tracks.ToList();
        for (var read = tracks.Count; read > 0 && (page.Total is { } total ? tracks.Count < total : read >= Part);)
        {
            var next = await api.BrowseAsync(provider, node, tracks.Count, sort, filter, null, ct);
            read = next.Items.Tracks.Count;
            tracks.AddRange(next.Items.Tracks);
        }
        return tracks.Count == page.Items.Tracks.Count ? page : page with { Items = page.Items with { Tracks = tracks }, Total = tracks.Count };
    }

    private static async Task<ItemStatus?> ReadMarkAsync(MultiroomClient api, ItemRef mark, CancellationToken ct)
    {
        var status = (await api.ItemStatusesAsync([mark], ct)).SingleOrDefault();
        return status is not null && status.Kind == mark.Kind && status.ProviderId == mark.ProviderId
            && status.ProviderItemId == mark.ProviderItemId ? status : null;
    }

    [RelayCommand] private Task ToggleAlbumLikeAsync() => ChangeAlbumMarkAsync(favorite: false);
    [RelayCommand] private Task ToggleAlbumFavoriteAsync() => ChangeAlbumMarkAsync(favorite: true);
    private Task ChangeAlbumMarkAsync(bool favorite)
    {
        if (Album is not { } album || AlbumMarks is not { } marks || AlbumRef is not { } mark) return Task.CompletedTask;
        return _keep(async (api, ct) =>
        {
            if (favorite && marks.Favorite) await api.RemoveFavoriteAsync(marks.FavoriteId!.Value, ct);
            else if (favorite) await api.AddFavoriteAsync(album, ct);
            else if (marks.Liked) await api.RemoveLikeAsync(marks.LikeId!.Value, ct);
            else await api.AddLikeAsync(album, ct);
            var status = await ReadMarkAsync(api, mark, ct);
            if (AlbumRef == mark) AlbumMarks = status;
            MarksChanged?.Invoke();
        });
    }

    // The play choices for the whole album or artist, or for one track of a list: that list played from it.
    [RelayCommand] private void PlayAlbum() { if (Album is { } album && HomeItem.Of(album) is { } item) SheetRequested?.Invoke(item); }
    [RelayCommand] private void PlayArtist()
    {
        if (Header?.Node is { Kind: BrowseKind.Artist } node && HomeItem.Of(new Artist(node.ProviderId, node.NodeId, node.Title) { ArtworkId = node.ArtworkId }) is { } item)
            SheetRequested?.Invoke(item);
    }
    // A long press on a row: an album's, artist's, book's or a playable list's play choices (a track's or station's
    // too); false for anything else, which has none.
    public bool RequestActions(MediaRow row)
    {
        var item = row.Node switch
        {
            { Kind: BrowseKind.Album } n when n.NodeId.StartsWith("book:", StringComparison.Ordinal) =>
                HomeItem.Of(new Audiobook($"{n.ProviderId}:{n.NodeId}", n.Title, ArtistOf(n.Subtitle)) { ArtworkId = n.ArtworkId }),
            { Kind: BrowseKind.Album } n => HomeItem.Of(new Album(n.ProviderId, n.NodeId, n.Title, ArtistOf(n.Subtitle)) { ArtworkId = n.ArtworkId }),
            { Kind: BrowseKind.Artist } n => HomeItem.Of(new Artist(n.ProviderId, n.NodeId, n.Title) { ArtworkId = n.ArtworkId }),
            null when row.Track is { } t => HomeItem.Of(t),
            null when row.Station is { } s => HomeItem.Of(s),
            // Any other list that plays whole (a playlist, a mix): queued as its node.
            { Playable: true } n => new HomeItem(n.Title, n.Subtitle ?? "", n.ArtworkId, new(Node: new(n.ProviderId, n.NodeId)), new MediaGroup(n.Title))
                { KindName = n.Kind == BrowseKind.Playlist ? "Playlist" : "" },
            _ => null,
        };
        if (item is null) return false;
        SheetRequested?.Invoke(item);
        return true;
    }
    [RelayCommand] private void PlayTrack(AlbumTrack? track) { if (track?.Row.Track is { } t) SheetRequested?.Invoke(HomeItem.InList(t, [.. track.List])); }

    [RelayCommand] private Task QueueAsync(string placement) { var (target, selected) = (_zone(), SelectedItem); return _keep(async (api, ct) =>
    {
        if (target is not { } zone) throw new ArgumentException("Choose or create a zone before adding music.");
        if (selected is not { Playable: true } row) return;
        var request = new AddItems(Tracks: row.Track is { } track ? [track] : null, Station: row.Station,
            Node: row.Node is { } node ? new(node.ProviderId, node.NodeId) : null,
            Next: placement == "next");
        var answer = placement == "now" ? await PlayNow.PlayAsync(api, zone, request, KeepQueueOnPlayNow(), null, ct)
            : await api.QueueAsync(zone, request, ct);
        Notice = Loc.T("Browser.AddedTo", _zoneName(zone));
        if (answer is { } json && json.TryGetProperty("refused", out var refused) && refused.GetArrayLength() > 0)
            Notice += Loc.T("Common.ItemsRefusedByServer", refused.GetArrayLength());
        if (answer is { } response && response.TryGetProperty("truncated", out var truncated) && truncated.GetBoolean())
            Notice += Loc.T("Browser.ContainerTooLarge");
        QueueChanged?.Invoke();
    }); }
    // "Play now" keeps the queue (PlayNow), as the app's settings say.
    public Func<bool> KeepQueueOnPlayNow { get; set; } = () => false;
}

public sealed record MediaRow(string Title, string Subtitle, BrowseNode? Node = null, Track? Track = null,
    RadioStation? Station = null, bool IsHeading = false, bool Grid = false, ArtworkCache? Cache = null)
{
    public bool IsList => !Grid;
    public bool IsContent => !IsHeading;
    public bool IsCover => Grid && !IsHeading;
    public bool IsRow => !Grid && !IsHeading;
    // What a cover is, as on Home's covers.
    public string? Kind => Node?.Kind switch
    {
        BrowseKind.Album => "Album", BrowseKind.Artist => "Artist", BrowseKind.Playlist => "Playlist", null when Track is not null => "Track",
        null when Station is not null => "Radio", _ => null,
    };
    public string? Artwork => Node?.ArtworkId ?? Track?.ArtworkId ?? Station?.ArtworkId;
    public bool Playable => Track is not null || Station is not null || Node?.Playable == true;
    public static MediaRow From(BrowseNode n) => new(n.Title, string.Join(" · ", new[] { n.Subtitle, n.Unplayable }.Where(s => !string.IsNullOrEmpty(s))), Node: n);
    public static IReadOnlyList<MediaRow> From(CatalogItems items) => [
        ..items.Tracks.Select(t => new MediaRow(t.Title, t.Artist ?? "", Track: t)),
        ..items.Stations.Select(s => new MediaRow(s.Name, s.Genre ?? "", Station: s)),
        // An album or artist is its provider's node, queued whole as the server GUI queues it.
        ..items.Albums.Select(a => From(new BrowseNode(a.ProviderId, a.ProviderItemId, a.Title, a.ArtworkId, BrowseKind.Album, a.Artist, Playable: true))),
        ..items.Artists.Select(a => From(new BrowseNode(a.ProviderId, a.ProviderItemId, a.Name, a.ArtworkId, BrowseKind.Artist, Playable: true))),
        ..(items.Playlists ?? []).Select(From)];
}

// A provider on Browse's first page: its name, what it holds (or why it cannot be browsed now) and its icon; Lists are
// its root's lists, its own page.
public sealed record BrowseSource(ProviderView Provider, string Title, string Summary, string Icon)
{
    public IReadOnlyList<BrowseNode> Lists => Provider.Root ?? [];
    public const string Folder = "M 3,7 L 9,7 L 11,9 L 21,9 L 21,19 L 3,19 Z";
    public const string Radio = "M 4,9 L 20,9 L 20,20 L 4,20 Z M 7,9 L 16,4 M 9,14.5 m -2,0 a 2,2 0 1,0 4,0 a 2,2 0 1,0 -4,0 M 14,13 L 17,13 M 14,16 L 17,16";
    public const string Cloud = "M 7,18 a 4,4 0 0,1 0,-8 a 6,6 0 0,1 11,1 a 3.5,3.5 0 0,1 0,7 Z";
    // The providers that browse and are ready (switched on, signed in, reachable), in the server's order.
    public static IReadOnlyList<BrowseSource> Of(IEnumerable<ProviderView> providers) => [.. providers
        .Where(p => p.Capabilities?.Contains("browse") == true && p.State == ProviderState.Ready)
        .Select(p => new BrowseSource(p, p.DisplayName is { Length: > 0 } name ? name : p.Id,
            string.Join(", ", (p.Root ?? []).Select(n => n.Title)),
            p.Id == "local" ? Folder : p.Capabilities!.Contains("liveStream") ? Radio : Cloud))];
}

// One track of an album's (or an artist's) list: its place, title, artist and length, and the whole list it plays in.
public sealed record AlbumTrack(int Number, MediaRow Row, IReadOnlyList<Track> List)
{
    public string Title => Row.Title;
    public string Artist => Row.Track?.Artist ?? "";
    public string Length => Row.Track?.Duration is { } length
        ? length.ToString(length.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss") : "";
}

// One section of an artist's page, its rows as an album's tracks: the artist's tracks as one row opening
// them (or, without that, the tracks themselves), then its albums (newest first), singles and EPs, similar
// artists, each with its title.
public sealed record DetailSection(string Title, IReadOnlyList<MediaRow> Rows, IReadOnlyList<AlbumTrack> Tracks)
{
    public bool HasTitle => Title.Length > 0;

    // The page's rows, split at their headings: the sections with albums first, then the rest. The artist's tracks
    // (Tidal's top tracks, the library's tracks) are left out, unless the artist has nothing else.
    public static IReadOnlyList<DetailSection> Of(IEnumerable<MediaRow> rows, string artist)
    {
        var parts = new List<(string Title, List<MediaRow> Rows)>();
        foreach (var row in rows)
        {
            if (row.IsHeading) parts.Add((row.Title, []));
            else { if (parts.Count == 0) parts.Add(("", [])); parts[^1].Rows.Add(row); }
        }
        static bool OfTracks((string Title, List<MediaRow> Rows) part) => part.Rows.Any(r => r.Track is not null);
        var shown = parts.Where(p => p.Rows.Count > 0).ToList();
        if (shown.Any(p => !OfTracks(p))) shown.RemoveAll(OfTracks);
        var sections = shown.Select(p => Section(p.Title, p.Rows, artist)).ToArray();
        static int Rank(DetailSection s) => s.Tracks.Count > 0 || s.Rows.Any(r => r.Node?.Kind == BrowseKind.Section && !s.HasTitle) ? 0
            : s.Rows.Any(r => r.Node?.Kind == BrowseKind.Album) ? 1 : 2;
        return [.. sections.OrderBy(Rank)];
    }

    // A section's whole list as one section: its nodes and its tracks, as they came.
    public static DetailSection List(IEnumerable<MediaRow> rows) => new DetailSection([], [], []).Extend(rows);

    // A section's whole list grows as more of it loads: only the new rows are added. All is the page's list
    // (BrowserView): the nodes, then the tracks.
    private readonly List<Track> _listed = [];
    public ObservableCollection<object> All { get; } = [];
    private DetailSection(ObservableCollection<MediaRow> rows, ObservableCollection<AlbumTrack> tracks, List<Track> listed)
        : this("", rows, tracks) => _listed = listed;
    public DetailSection Extend(IEnumerable<MediaRow> rows)
    {
        if (Rows is not ObservableCollection<MediaRow> shownRows || Tracks is not ObservableCollection<AlbumTrack> shownTracks)
            throw new InvalidOperationException("Only a section's whole list grows.");
        foreach (var row in rows)
        {
            if (row.Node is not null) { All.Insert(shownRows.Count, row with { Grid = false }); shownRows.Add(row); }
            if (row.Track is { } track)
            {
                _listed.Add(track);
                var shown = new AlbumTrack(_listed.Count, row, _listed);
                shownTracks.Add(shown); All.Add(shown);
            }
        }
        return this;
    }

    private static DetailSection Section(string title, List<MediaRow> rows, string artist)
    {
        var tracks = rows.Select(r => r.Track).OfType<Track>().ToArray();
        if (tracks.Length > 0)
        {
            // The section's own node ("More Top tracks") opens all of them: one row in their place.
            if ((rows.FirstOrDefault(r => r.Node?.Kind == BrowseKind.Section) ?? rows.FirstOrDefault(r => r.Node is not null)) is { } all)
                return new("", [all with { Title = title, Node = all.Node! with { ArtworkId = all.Node.ArtworkId ?? tracks[0].ArtworkId },
                    Subtitle = string.Join(", ", tracks.Take(3).Select(t => t.Title)) + (tracks.Length > 3 ? ", …" : "") }], []);
            return new(title, [], [.. rows.Where(r => r.Track is not null).Select((row, i) => new AlbumTrack(i + 1, row, tracks))]);
        }
        var nodes = rows.Where(r => r.Node is not null).Select(r => r with { Subtitle = Without(r.Node!.Subtitle, artist) });
        // Albums newest first, by the year in their subtitle; the rest (and "More ...") after them as they came.
        return new(title, [.. nodes.OrderBy(r => r.Node!.Kind == BrowseKind.Section ? 1 : 0).ThenByDescending(r => Year(r.Node!.Subtitle) ?? int.MinValue)], []);
    }
    private static string Without(string? subtitle, string artist) =>
        string.Join(" · ", (subtitle ?? "").Split(" · ").Where(p => p.Length > 0 && p != artist));
    private static int? Year(string? subtitle) =>
        (subtitle ?? "").Split(" · ").Select(p => p.Length == 4 && int.TryParse(p, out var y) ? y : (int?)null).FirstOrDefault(y => y is not null);
}
