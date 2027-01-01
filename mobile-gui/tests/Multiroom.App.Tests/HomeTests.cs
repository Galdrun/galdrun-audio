using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Multiroom.App.Api;

namespace Multiroom.App.Tests;

public sealed class HomeTests
{
    private static readonly Favorite Song = new(9, DateTimeOffset.UnixEpoch,
        new Track("fourth", "song:1", "Favourite song", "An artist") { ArtworkId = "album:1" });
    private static readonly Favorite Station = new(3, DateTimeOffset.UnixEpoch,
        new RadioStation("radio", "station:1", "Favourite radio", "Jazz"));

    [AvaloniaFact]
    public async Task Play_now_keeping_the_queue_adds_after_the_playing_track_and_plays_what_was_added()
    {
        Track[] album = [new("local", "track:1", "One"), new("local", "track:2", "Two")];
        var playing = new Track("local", "track:9", "Playing");
        var requests = new List<string>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (r, ct) =>
        {
            if (r.RequestUri!.AbsolutePath == "/api/v1/items/status") return FakeHttp.Json("[]");
            requests.Add($"{r.Method} {r.RequestUri.AbsolutePath} {(r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct))}");
            // The server put them after the current item (5), before the rest (6).
            return r.RequestUri.AbsolutePath.EndsWith("/queue/items", StringComparison.Ordinal)
                ? BrowserTests.Reply(new QueueState("living", [new(5, playing), new(31, album[0]), new(32, album[1]), new(6, playing)],
                    RepeatMode.Off, false, QueueTransport.Playing, Current: 5))
                : FakeHttp.Json("{}");
        }));
        var home = new HomeViewModel(action => action(api, TestContext.Current.CancellationToken), () => "living") { KeepQueueOnPlayNow = () => true };
        await home.OpenSheetCommand.ExecuteAsync(HomeItem.Of(new Album("local", "album:1", "Record")));
        await home.PlayNowCommand.ExecuteAsync(null);
        using (var body = JsonDocument.Parse(requests[0][(requests[0].IndexOf('{'))..]))
        {
            Assert.False(body.RootElement.TryGetProperty("replace", out var replace) && replace.GetBoolean());
            Assert.True(body.RootElement.GetProperty("next").GetBoolean());
        }
        Assert.Equal("POST /api/v1/zones/living/play {\"item\":31}", requests[1]);
        // A track picked from a list starts there.
        requests.Clear();
        await home.OpenSheetCommand.ExecuteAsync(HomeItem.InList(album[1], album));
        await home.PlayNowCommand.ExecuteAsync(null);
        Assert.Equal("POST /api/v1/zones/living/play {\"item\":32}", requests[1]);
    }

    [AvaloniaFact]
    public async Task Play_now_queues_the_whole_list_in_the_selected_zone_and_starts_at_the_picked_track()
    {
        Track[] album = [new("local", "track:1", "One"), new("local", "track:2", "Two"), new("local", "track:3", "Three")];
        var requests = new List<string>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (r, ct) =>
        {
            if (r.RequestUri!.AbsolutePath == "/api/v1/items/status") return FakeHttp.Json("[]");
            requests.Add($"{r.Method} {r.RequestUri.AbsolutePath} {(r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct))}");
            return r.RequestUri.AbsolutePath.EndsWith("/queue/items", StringComparison.Ordinal)
                ? BrowserTests.Reply(new QueueState("living", [new(21, album[0]), new(22, album[1]), new(23, album[2])], RepeatMode.Off, false, QueueTransport.Stopped))
                : FakeHttp.Json("{}");
        }));
        var home = new HomeViewModel(action => action(api, TestContext.Current.CancellationToken), () => "living");
        await home.OpenSheetCommand.ExecuteAsync(HomeItem.InList(album[1], album));
        await home.PlayNowCommand.ExecuteAsync(null);
        Assert.False(home.IsSheetOpen);
        Assert.Equal(2, requests.Count);
        Assert.StartsWith("POST /api/v1/zones/living/queue/items ", requests[0]);
        using (var body = JsonDocument.Parse(requests[0][(requests[0].IndexOf('{'))..]))
        {
            Assert.True(body.RootElement.GetProperty("replace").GetBoolean());
            Assert.Equal(3, body.RootElement.GetProperty("tracks").GetArrayLength());
        }
        Assert.Equal("POST /api/v1/zones/living/play {\"item\":22}", requests[1]);
        // Play next adds the picked track alone.
        requests.Clear();
        await home.PlayNextCommand.ExecuteAsync(HomeItem.InList(album[1], album));
        using (var body = JsonDocument.Parse(requests[0][(requests[0].IndexOf('{'))..]))
            Assert.Equal("track:2", Assert.Single(body.RootElement.GetProperty("tracks").EnumerateArray()).GetProperty("providerItemId").GetString());
    }

    [AvaloniaFact]
    public void A_refresh_with_the_same_items_keeps_the_shown_covers()
    {
        var shelf = new HomeShelf("Favourites", "M 0,0", "Nothing yet.");
        shelf.Set([HomeItem.From(Song), HomeItem.From(Station)]);
        var shown = shelf.Items.ToArray(); var all = shelf.All; var changes = 0;
        shelf.Items.CollectionChanged += (_, _) => changes++;
        // Equal, but read anew (a track item's list is a new instance).
        shelf.Set([HomeItem.From(Song), HomeItem.From(Station)]);
        Assert.Equal(0, changes); Assert.Same(all, shelf.All); Assert.Equal(shown, shelf.Items, ReferenceEqualityComparer.Instance);
        // A changed item (here saved again, with a new id) is replaced alone; a removed one goes.
        shelf.Set([HomeItem.From(Song with { Id = 10 })]);
        Assert.Equal(10, shelf.Items.Single().Items.Favorite); Assert.Single(shelf.All);
    }

    [AvaloniaFact]
    public async Task Refresh_preserves_server_order_and_reads_external_changes()
    {
        Favorite[] favourites = [Song, Station];
        using var api = new MultiroomClient("http://fake", "test-token", new FakeHttp((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("Bearer test-token", request.Headers.Authorization?.ToString());
            return Task.FromResult(request.RequestUri!.AbsolutePath == "/api/v1/favorites" ? BrowserTests.Reply(favourites)
                : FakeHttp.Json("{\"error\":\"notFound\",\"message\":\"\"}", System.Net.HttpStatusCode.NotFound));
        }));
        var home = new HomeViewModel(action => action(api, TestContext.Current.CancellationToken), () => "living");
        await home.RefreshAsync();
        Assert.Equal([9L, 3L], home.Favourites.Items.Select(item => item.Items.Favorite!.Value));
        Assert.Equal("An artist", home.Favourites.Items[0].Subtitle);
        Assert.Equal(Song.Item.ArtworkId, home.Favourites.Items[0].Artwork);
        Assert.Equal("Jazz", home.Favourites.Items[1].Subtitle);
        Assert.Equal(["Track", "Radio"], home.Favourites.Items.Select(item => item.Kind));
        Assert.False(home.Favourites.IsEmpty);
        // A server without proposals, likes or history still shows its favourites.
        Assert.True(home.ForYou.IsEmpty); Assert.True(home.Liked.IsEmpty); Assert.True(home.Recent.IsEmpty);
        favourites = [Station];
        await home.RefreshAsync();
        Assert.Equal(3, Assert.Single(home.Favourites.Items).Items.Favorite);
        home.Reset(); Assert.True(home.Favourites.IsEmpty);
    }

    [AvaloniaTheory]
    [InlineData("end")] [InlineData("next")] [InlineData("replace")] [InlineData("keep")] [InlineData("playlist")]
    public async Task A_whole_tab_queues_its_albums_in_order_and_its_tracks_at_once(string action)
    {
        var requests = new List<string>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (request, ct) =>
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            using var json = body.Length > 0 ? JsonDocument.Parse(body) : null;
            var root = json?.RootElement;
            string Flag(string name) => root is { } r && r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True ? " " + name : "";
            var what = root is { } x && x.TryGetProperty("node", out var node) && node.ValueKind == JsonValueKind.Object ? node.GetProperty("id").GetString()
                : root is { } y && y.TryGetProperty("tracks", out var tracks) && tracks.ValueKind == JsonValueKind.Array ? $"{tracks.GetArrayLength()} tracks" : "";
            requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath} {what}{Flag("next")}{Flag("replace")}".Trim());
            return FakeHttp.Json("{}");
        }));
        var home = new HomeViewModel(action => action(api, TestContext.Current.CancellationToken), () => "living") { KeepQueueOnPlayNow = () => action == "keep" };
        home.ForYou.Set([HomeItem.Of(new Album("local", "a1", "One")), HomeItem.Of(new Track("local", "t1", "Song")), HomeItem.Of(new Album("local", "a2", "Two")),
            HomeItem.Of(new Album("local", "a3", "Three")), HomeItem.Of(new Track("local", "t2", "Other"))]);
        Assert.Null(home.ForYou.WholeKind(null)); Assert.Null(home.ForYou.WholeKind("Artist"));
        var albums = home.ForYou.WholeKind("Album")!;
        Assert.Equal("All albums", albums.Title); Assert.Equal("Albums", albums.Kind);
        await home.OpenSheetCommand.ExecuteAsync(albums);
        Assert.False(home.CanLike); Assert.False(home.CanFavorite); Assert.Empty(requests); // No like or favourite for a whole list.
        var playlist = new Playlist(4, "Mix", 0, DateTimeOffset.UnixEpoch, 0);
        switch (action)
        {
            case "end": await home.QueueCommand.ExecuteAsync(albums); break;
            case "next": await home.PlayNextCommand.ExecuteAsync(albums); break;
            case "playlist": await home.AddToPlaylistCommand.ExecuteAsync(playlist); break;
            default: await home.PlayNowCommand.ExecuteAsync(null); break;
        }
        string Q(string id, string flags = "") => $"POST /api/v1/zones/living/queue/items {id}{flags}";
        string[] expected = action switch
        {
            "end" => [Q("a1"), Q("a2"), Q("a3")],
            "next" => [Q("a3", " next"), Q("a2", " next"), Q("a1", " next")],
            "replace" => [Q("a1", " replace"), "POST /api/v1/zones/living/play", Q("a2"), Q("a3")],
            "keep" => [Q("a3", " next"), Q("a2", " next"), Q("a1", " next"), "POST /api/v1/zones/living/play"],
            _ => ["POST /api/v1/playlists/4/entries a1", "POST /api/v1/playlists/4/entries a2", "POST /api/v1/playlists/4/entries a3"]
        };
        Assert.Equal(expected, requests);
        // Tracks go in one request.
        requests.Clear();
        await home.QueueCommand.ExecuteAsync(home.ForYou.WholeKind("Track"));
        Assert.Equal([Q("2 tracks")], requests);
    }

    [AvaloniaFact]
    public async Task Asking_for_new_proposals_starts_a_run_and_turns_until_it_ends()
    {
        var running = false; var refreshes = 0;
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/ai/proposals/refresh" when request.Method == HttpMethod.Post => Run(++refreshes),
            "/api/v1/ai/proposals" => BrowserTests.Reply(new ProposalsView(true, [], [], [], [], Run: running ? new(1, ProposalRunState.Running) : null)),
            "/api/v1/favorites" => FakeHttp.Json("[]"),
            _ => FakeHttp.Json("[]")
        })));
        HttpResponseMessage Run(int _) { running = true; return FakeHttp.Json("""{"id":1,"state":"running"}"""); }
        var home = new HomeViewModel(action => action(api, TestContext.Current.CancellationToken), () => "living");
        Assert.False(home.RefreshProposalsCommand.CanExecute(null)); // No AI known yet.
        await home.RefreshAsync();
        Assert.True(home.CanPropose); Assert.False(home.IsProposing); Assert.True(home.RefreshProposalsCommand.CanExecute(null));
        await home.RefreshProposalsCommand.ExecuteAsync(null);
        Assert.Equal(1, refreshes); Assert.True(home.IsProposing); Assert.False(home.RefreshProposalsCommand.CanExecute(null));
        running = false; await home.RefreshAsync(); // proposals.changed
        Assert.False(home.IsProposing);
        home.OpenShelf = home.ForYou; Assert.True(home.IsForYouOpen);
        home.OpenShelf = home.Favourites; Assert.False(home.IsForYouOpen);
    }

    [AvaloniaFact]
    public async Task For_you_hides_without_an_ai_unless_it_keeps_proposals()
    {
        var ai = false; ProposalItem[] tracks = [];
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/ai/proposals" => BrowserTests.Reply(new ProposalsView(ai, tracks, [], [], [])),
            _ => FakeHttp.Json("[]")
        })));
        var home = new HomeViewModel(action => action(api, TestContext.Current.CancellationToken), () => "living");
        await home.RefreshAsync();
        Assert.False(home.ForYou.IsShown); Assert.True(home.Favourites.IsShown);
        tracks = [new ProposalItem(1, new Track("tidal", "t1", "Kept"))];
        await home.RefreshAsync();
        Assert.True(home.ForYou.IsShown);
        tracks = []; ai = true;
        await home.RefreshAsync();
        Assert.True(home.ForYou.IsShown);
    }

    [AvaloniaFact]
    public async Task For_you_liked_and_recent_shelves_queue_what_each_item_is()
    {
        var album = new Album("tidal", "album:7", "Night", "Band");
        var book = new Audiobook("local:book:3", "A book");
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/favorites" => FakeHttp.Json("[]"),
            "/api/v1/ai/proposals" => BrowserTests.Reply(new ProposalsView(true,
                [new(1, new Track("local", "track:1", "Proposed"), "You like this")], [new(2, album)], [], [new(3, book)])),
            "/api/v1/likes" => BrowserTests.Reply(new LikedItem[] {
                new(4, DateTimeOffset.UnixEpoch, new Track("radio-metadata", "x", "Heard")),
                new(5, DateTimeOffset.UnixEpoch, new Track("radio-metadata", "y", "Found"), new(new Track("tidal", "track:9", "Found it"), false)),
                new(6, DateTimeOffset.UnixEpoch, new Artist("local", "artist:1", "Singer")) }),
            "/api/v1/history" => BrowserTests.Reply(new HistoryPage([
                new(1, "zone-1", new Track("local", "track:1", "Again", "Band"), DateTimeOffset.UnixEpoch),
                new(2, "zone-1", new Track("local", "track:1", "Again", "Band"), DateTimeOffset.UnixEpoch),
                new(0, "", album, DateTimeOffset.UnixEpoch), new(-1, "", new RadioStation("tunein", "station:s1", "FM"), DateTimeOffset.UnixEpoch),
                new(-2, "", new PlaylistRef(7, "Mine"), DateTimeOffset.UnixEpoch), new(-3, "", new MediaNode("local", "folder:/m", "m"), DateTimeOffset.UnixEpoch)], 0, 6)),
            _ => throw new InvalidOperationException(request.RequestUri.ToString())
        })));
        var home = new HomeViewModel(action => action(api, TestContext.Current.CancellationToken), () => "zone-1", z => z == "" ? "" : "Kitchen");
        await home.RefreshAsync();
        Assert.Equal(["Proposed", "Night", "A book"], home.ForYou.Items.Select(i => i.Title));
        Assert.Equal("You like this", home.ForYou.Items[0].Reason);
        Assert.Equal(new NodeReference("tidal", "album:7"), home.ForYou.Items[1].Items.Node);
        Assert.Equal(new NodeReference("local", "book:3"), home.ForYou.Items[2].Items.Node);
        Assert.Equal(["Track", "Album", "Book"], home.ForYou.Items.Select(i => i.Kind));
        Assert.Equal(["Singer", "Found it"], home.Liked.Items.Select(i => i.Title));
        Assert.Equal(["Artist", "Track"], home.Liked.Items.Select(i => i.Kind));
        Assert.Equal(["Again", "Night", "FM", "Mine", "m"], home.Recent.Items.Select(i => i.Title));
        Assert.Equal(["Track", "Album", "Radio", "Playlist", ""], home.Recent.Items.Select(i => i.Kind));
        Assert.Equal("Band · Kitchen", home.Recent.Items[0].Subtitle);
        Assert.Equal((new NodeReference("tidal", "album:7"), 7L, new NodeReference("local", "folder:/m")),
            (home.Recent.Items[1].Items.Node, home.Recent.Items[3].Items.Playlist, home.Recent.Items[4].Items.Node));
    }

    [AvaloniaTheory]
    [InlineData("now")] [InlineData("next")] [InlineData("end")]
    public async Task Favourite_actions_queue_the_stored_reference_and_play_after_replace(string placement)
    {
        var play = placement == "now";
        var requests = new List<string>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (request, ct) =>
        {
            requests.Add(request.RequestUri!.AbsolutePath);
            if (requests.Count == 1)
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                Assert.Equal(9, body.RootElement.GetProperty("favorite").GetInt64());
                Assert.Equal(play, body.RootElement.GetProperty("replace").GetBoolean());
                Assert.Equal(placement == "next", body.RootElement.GetProperty("next").GetBoolean());
                Assert.False(body.RootElement.TryGetProperty("tracks", out _));
            }
            else Assert.Null(request.Content);
            return FakeHttp.Json("{}");
        }));
        var home = new HomeViewModel(action => action(api, TestContext.Current.CancellationToken), () => "living / room");
        await (placement switch { "now" => home.PlayCommand, "next" => home.PlayNextCommand, _ => home.QueueCommand }).ExecuteAsync(HomeItem.From(Song));
        Assert.Equal("/api/v1/zones/living%20%2F%20room/queue/items", requests[0]);
        Assert.Equal(play ? 2 : 1, requests.Count);
        if (play) Assert.EndsWith("/play", requests[1]);
    }

    [AvaloniaFact]
    public async Task No_zone_and_rejected_queue_never_start_playback()
    {
        var calls = 0;
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((_, _) =>
        {
            calls++;
            return Task.FromResult(FakeHttp.Json("{\"error\":\"unavailable\",\"message\":\"private\"}",
                System.Net.HttpStatusCode.ServiceUnavailable));
        }));
        string? zone = null;
        var home = new HomeViewModel(action => action(api, TestContext.Current.CancellationToken), () => zone);
        await Assert.ThrowsAsync<ArgumentException>(() => home.PlayCommand.ExecuteAsync(HomeItem.From(Song)));
        Assert.Equal(0, calls);
        zone = "living";
        await Assert.ThrowsAsync<ApiException>(() => home.PlayCommand.ExecuteAsync(HomeItem.From(Song)));
        Assert.Equal(1, calls);
    }

    [AvaloniaFact]
    public async Task A_cancelled_refresh_preserves_the_previous_shelf()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (_, ct) =>
        { stop.Cancel(); await Task.Delay(Timeout.Infinite, ct); return FakeHttp.Json("[]"); }));
        var home = new HomeViewModel(action => action(api, stop.Token), () => "living");
        home.Favourites.Set([HomeItem.From(Song)]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(home.RefreshAsync);
        Assert.Equal(9, Assert.Single(home.Favourites.Items).Items.Favorite);
        Assert.False(home.IsLoading);
    }

    [AvaloniaTheory]
    [InlineData(390, 844)] [InlineData(900, 850)] [InlineData(1440, 950)]
    public void Home_shelves_render_and_navigation_updates_visibility(int width, int height)
    {
        var view = new MainView(loadPreferences: false);
        var model = (ShellViewModel)view.DataContext!;
        model.Playback.Apply(PlaybackTests.Snapshot());
        model.Home.Favourites.Set([HomeItem.From(Song), HomeItem.From(Station)]);
        var window = new Window { Width = width, Height = height, Content = view };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            model.SelectedPage = "Home"; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var home = Assert.Single(view.GetVisualDescendants().OfType<HomeView>());
            Assert.True(home.IsEffectivelyVisible); Assert.True(home.Bounds.Height > 200);
            // Home starts right under the toolbar and the page margin, with no empty status row above it.
            Assert.Equal(48 + 16, home.TranslatePoint(new Point(), view)!.Value.Y, 1);
            var shelf = Assert.Single(home.GetVisualDescendants().OfType<ListBox>(), list => list.IsEffectivelyVisible);
            Assert.Equal(2, shelf.ItemCount);
            Assert.InRange(shelf.Bounds.Width, 150, width);
            var labels = home.GetVisualDescendants().OfType<TextBlock>().Select(label => label.Text).ToArray();
            Assert.Equal(["For you", "Favourites", "Liked", "Last played"], labels.Where(text => text is "For you" or "Favourites" or "Liked" or "Last played"));
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(), label => label.IsEffectivelyVisible && label.Text == "GALDRUN");
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible && Equals(button.Content, "Refresh"));
            var more = Assert.Single(home.GetVisualDescendants().OfType<Button>(), button => button.IsEnabled && Equals(button.Content, "See all")); // The empty shelves' are only hidden.
            // The label sits on the shelf title's centre line, not at the top of the button.
            double Middle(Visual v) => v.TranslatePoint(new Point(0, v.Bounds.Height / 2), home)!.Value.Y;
            Assert.Equal(Middle(home.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Favourites")),
                Middle(more.GetVisualDescendants().OfType<TextBlock>().Single()), 1);
            more.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs();
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            // "See all" shows the shelf's covers as a grid on Home under a fixed header with back on its right.
            Assert.Same(model.Home.Favourites, model.Home.OpenShelf);
            Assert.False(home.FindControl<ScrollViewer>("HomeScroll")!.IsEffectivelyVisible);
            var grid = home.FindControl<CoverGrid>("ShelfGrid")!;
            Assert.True(grid.IsEffectivelyVisible);
            var divider = home.FindControl<Border>("ShelfDivider")!;
            Assert.True(divider.IsEffectivelyVisible); Assert.Equal(1, divider.Bounds.Height);
            Assert.True(divider.TranslatePoint(new Point(), home)!.Value.Y < grid.TranslatePoint(new Point(), home)!.Value.Y);
            Assert.Equal(2, grid.GetVisualDescendants().OfType<ArtworkView>().Count(a => a.IsEffectivelyVisible));
            // The columns fill the width: each cover scales up to its column, never below its shelf size.
            var columns = grid.Rows.Columns;
            var cells = grid.Rows.GetVisualDescendants().OfType<Viewbox>().Where(v => v.IsEffectivelyVisible && v.GetVisualDescendants().OfType<ArtworkView>().Any()).ToArray();
            Assert.Equal(2, cells.Length);
            var space = grid.Bounds.Width - grid.RowsMargin.Left - grid.RowsMargin.Right;
            Assert.All(cells, cell => Assert.Equal(space / columns - 14, cell.Bounds.Width, tolerance: 1.0));
            // The list runs to the right edge (its scroll bar there); its covers keep the page's 16 px.
            Assert.Equal(home.Bounds.Width, grid.TranslatePoint(new Point(grid.Bounds.Width, 0), home)!.Value.X, 0.5);
            Assert.Equal(home.Bounds.Width - 16, cells[^1].TranslatePoint(new Point(cells[^1].Bounds.Width, 0), home)!.Value.X + (columns - 2) * (space / columns), 1.0);
            Assert.All(cells, cell => Assert.True(cell.Bounds.Width >= 100));
            if (width == 390) Assert.Equal(3, columns);
            // A few covers keep their own height: rows are not spread over the page.
            var items = grid.Rows;
            Assert.Equal(items.DesiredSize.Height - items.Margin.Bottom, items.Bounds.Height, tolerance: 1.0);
            // No back button of its own: the header's back arrow, in the hamburger's place, closes the shelf.
            var back = view.FindControl<Button>("BackButton")!; var hamburger = view.FindControl<Button>("HamburgerButton")!;
            Assert.True(back.IsEffectivelyVisible); Assert.False(hamburger.IsVisible);
            back.Command!.Execute(null); Dispatcher.UIThread.RunJobs();
            Assert.Null(model.Home.OpenShelf); Assert.False(back.IsVisible); Assert.True(hamburger.IsEffectivelyVisible);
            model.Home.OpenShelf = model.Home.Favourites; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(home.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && Equals(b.Content, "Back"));
            // No scrollbars anywhere on Home; swiping still scrolls.
            Assert.All(home.GetVisualDescendants().OfType<ScrollViewer>(), viewer =>
            {
                Assert.NotEqual(Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, viewer.VerticalScrollBarVisibility);
                Assert.NotEqual(Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, viewer.HorizontalScrollBarVisibility);
                Assert.NotEqual(Avalonia.Controls.Primitives.ScrollBarVisibility.Visible, viewer.VerticalScrollBarVisibility);
                Assert.NotEqual(Avalonia.Controls.Primitives.ScrollBarVisibility.Visible, viewer.HorizontalScrollBarVisibility);
            });
            // A right click anywhere but a cover (whose own right click opens its sheet) is the desktop's back.
            var below = new Point(window.Bounds.Width / 2, divider.TranslatePoint(new Point(), window)!.Value.Y - 12);
            window.MouseDown(below, MouseButton.Right); window.MouseUp(below, MouseButton.Right);
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Null(model.Home.OpenShelf); Assert.False(model.GoBack()); Assert.True(home.FindControl<ScrollViewer>("HomeScroll")!.IsEffectivelyVisible);
            // On a plain button too, without pressing it.
            model.Home.OpenShelf = model.Home.Favourites; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var search = view.FindControl<Button>("SearchButton")!;
            var onSearch = search.TranslatePoint(new Point(search.Bounds.Width / 2, search.Bounds.Height / 2), window)!.Value;
            window.MouseDown(onSearch, MouseButton.Right); window.MouseUp(onSearch, MouseButton.Right); Dispatcher.UIThread.RunJobs();
            Assert.Null(model.Home.OpenShelf); Assert.Equal("Home", model.SelectedPage);
            model.SelectedPage = "Favourites";
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.False(home.IsEffectivelyVisible);
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Refresh"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Sheet_reads_marks_likes_plays_in_a_room_and_adds_to_a_playlist()
    {
        var requests = new List<string>(); var bodies = new List<string>(); var liked = false;
        var playlist = new Playlist(4, "Evening", 0, DateTimeOffset.UnixEpoch, 0);
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (request, ct) =>
        {
            var route = $"{request.Method} {request.RequestUri!.AbsolutePath}"; requests.Add(route);
            if (request.Content is not null) bodies.Add(await request.Content.ReadAsStringAsync(ct));
            if (route == "POST /api/v1/likes") liked = true;
            return route switch
            {
                "POST /api/v1/items/status" => BrowserTests.Reply(new[] { new ItemStatus(LikeKind.Track, "fourth", "song:1", liked, true, liked ? 7 : null, 9) }),
                "POST /api/v1/likes" => BrowserTests.Reply(new LikedItem(7, DateTimeOffset.UnixEpoch, Song.Item)),
                "GET /api/v1/playlists" => BrowserTests.Reply(new[] { playlist }),
                _ => FakeHttp.Json(route.StartsWith("GET", StringComparison.Ordinal) ? "[]" : "{}")
            };
        }));
        // Play in room replaces the queue there even when Play now keeps it.
        var home = new HomeViewModel(action => action(api, TestContext.Current.CancellationToken), () => "living") { KeepQueueOnPlayNow = () => true };
        string? playedIn = null; home.PlayedIn += zone => playedIn = zone;
        await home.OpenSheetCommand.ExecuteAsync(HomeItem.From(Song));
        Assert.True(home.IsSheetOpen); Assert.True(home.IsActionsStep);
        Assert.True(home.CanLike); Assert.True(home.CanFavorite); Assert.True(home.CanAddToPlaylist);
        Assert.False(home.IsLiked); Assert.True(home.FavoriteSaved);
        await home.ToggleLikeCommand.ExecuteAsync(null);
        Assert.Contains("POST /api/v1/likes", requests); Assert.True(home.IsLiked);
        // Play in a room: the chosen zone's queue is replaced and played, and the app follows it.
        home.ChooseZoneCommand.Execute(null); Assert.True(home.IsZonesStep);
        requests.Clear(); bodies.Clear(); await home.PlayInCommand.ExecuteAsync("kitchen");
        Assert.Equal(["POST /api/v1/zones/kitchen/queue/items", "POST /api/v1/zones/kitchen/play"], requests);
        using (var body = JsonDocument.Parse(bodies[0]))
        { Assert.True(body.RootElement.GetProperty("replace").GetBoolean()); Assert.False(body.RootElement.TryGetProperty("next", out var next) && next.GetBoolean()); }
        Assert.Equal("kitchen", playedIn); Assert.False(home.IsSheetOpen);
        // Add to playlist lists the playlists, then adds the track.
        await home.OpenSheetCommand.ExecuteAsync(HomeItem.From(Song));
        await home.ChoosePlaylistCommand.ExecuteAsync(null);
        Assert.True(home.IsPlaylistsStep); Assert.Equal(playlist, Assert.Single(home.Playlists));
        requests.Clear(); await home.AddToPlaylistCommand.ExecuteAsync(playlist);
        Assert.Equal(["POST /api/v1/playlists/4/entries"], requests); Assert.False(home.IsSheetOpen);
        // Albums have no marks; the server adds an album's tracks from its node.
        await home.OpenSheetCommand.ExecuteAsync(HomeItem.From(new ProposalItem(1, new Album("tidal", "album:7", "Night", "Band"))));
        Assert.False(home.CanLike); Assert.False(home.CanFavorite); Assert.True(home.CanAddToPlaylist); Assert.True(home.IsActionsStep);
        await home.ChoosePlaylistCommand.ExecuteAsync(null);
        requests.Clear(); bodies.Clear(); await home.AddToPlaylistCommand.ExecuteAsync(playlist);
        Assert.Equal(["POST /api/v1/playlists/4/entries"], requests);
        using (var body = JsonDocument.Parse(Assert.Single(bodies)))
        {
            Assert.False(body.RootElement.TryGetProperty("tracks", out _));
            Assert.Equal("album:7", body.RootElement.GetProperty("node").GetProperty("id").GetString());
        }
        // A station is one entry.
        await home.OpenSheetCommand.ExecuteAsync(HomeItem.From(Station));
        Assert.True(home.CanAddToPlaylist);
        await home.ChoosePlaylistCommand.ExecuteAsync(null);
        requests.Clear(); bodies.Clear(); await home.AddToPlaylistCommand.ExecuteAsync(playlist);
        Assert.Contains("POST /api/v1/playlists/4/entries", requests);
        Assert.Contains(bodies, b => JsonDocument.Parse(b).RootElement.TryGetProperty("station", out var s)
            && s.GetProperty("providerItemId").GetString() == "station:1");
        // Artists are not added to playlists.
        await home.OpenSheetCommand.ExecuteAsync(HomeItem.From(new ProposalItem(2, new Artist("local", "artist:1", "Singer"))));
        Assert.False(home.CanAddToPlaylist);
        // The opener chooses the buttons (Now Playing's cover); opened again as usual, all of them show.
        await home.ShowSheet(HomeItem.From(Station), SheetActions.PlayInRoom | SheetActions.AddToPlaylist);
        Assert.True(home.CanAddToPlaylist); Assert.True(home.ShowPlayInRoom);
        Assert.False(home.ShowAddAtEnd); Assert.False(home.ShowAddNext); Assert.False(home.ShowPlayNow);
        await home.OpenSheetCommand.ExecuteAsync(HomeItem.From(Station));
        Assert.True(home.ShowAddAtEnd); Assert.True(home.ShowAddNext); Assert.True(home.ShowPlayNow);
    }

    [AvaloniaFact]
    public void Back_from_a_page_opened_on_see_all_returns_to_see_all()
    {
        var model = new ShellViewModel { SelectedPage = "Home" }; model.Playback.Apply(PlaybackTests.Snapshot());
        model.Home.OpenShelf = model.Home.Favourites;
        model.NavigateCommand.Execute("Zone Setup"); Assert.Null(model.Home.OpenShelf);
        model.OpenVolumeCommand.Execute(null);
        Assert.True(model.GoBack()); Assert.Equal("Zone Setup", model.SelectedPage);
        Assert.True(model.GoBack()); Assert.Equal("Home", model.SelectedPage); Assert.Same(model.Home.Favourites, model.Home.OpenShelf);
        model.Home.CloseShelfCommand.Execute(null); model.NavigateCommand.Execute("Queue");
        Assert.True(model.GoBack()); Assert.Null(model.Home.OpenShelf);
    }

    [AvaloniaTheory]
    [InlineData("Settings", "Zone Setup")]
    [InlineData("Settings", "Volume")]
    [InlineData("Providers", "Zone Setup")]
    [InlineData("Providers", "Volume")]
    public void Back_from_a_page_opened_on_a_section_returns_to_the_section(string page, string over)
    {
        var model = new ShellViewModel { SelectedPage = "Home" }; model.Playback.Apply(PlaybackTests.Snapshot());
        model.NavigateCommand.Execute(page);
        SectionedViewModel sections = page == "Settings" ? model.Settings : model.ProviderSettings;
        var key = sections.Sections[0].Key;
        sections.OpenSectionCommand.Execute(key);
        if (over == "Volume") model.OpenVolumeCommand.Execute(null); else model.NavigateCommand.Execute(over);
        Assert.Equal(over, model.SelectedPage);
        Assert.True(model.GoBack()); Assert.Equal(page, model.SelectedPage); Assert.Equal(key, sections.Section);
        Assert.True(model.GoBack()); Assert.Equal(page, model.SelectedPage); Assert.Null(sections.Section);
        // Opened from the menu, the page shows its overview.
        sections.OpenSectionCommand.Execute(key); model.NavigateCommand.Execute("Queue"); model.NavigateCommand.Execute(page);
        Assert.Null(sections.Section);
    }

    [AvaloniaFact]
    public void Covers_open_the_item_sheet_and_albums_in_browse()
    {
        var view = new MainView(loadPreferences: false);
        var model = (ShellViewModel)view.DataContext!;
        model.Home.Favourites.Set([HomeItem.From(Station), HomeItem.From(new ProposalItem(1, new Album("tidal", "album:7", "Night", "Band")))]);
        var window = new Window { Width = 390, Height = 844, Content = view };
        try
        {
            window.Show(); model.SelectedPage = "Home"; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var home = Assert.Single(view.GetVisualDescendants().OfType<HomeView>());
            var covers = home.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("cover") && b.IsEffectivelyVisible).ToArray();
            Assert.Equal(2, covers.Length);
            var sheet = view.FindControl<Grid>("ItemSheet")!;
            void Click(Visual target, MouseButton button = MouseButton.Left)
            {
                var at = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
                window.MouseDown(at, button); window.MouseUp(at, button); Dispatcher.UIThread.RunJobs();
            }
            // Closed, the sheet takes no input.
            Assert.False(sheet.IsHitTestVisible); Assert.False(view.FindControl<Border>("SheetPanel")!.IsEffectivelyEnabled);
            // No "⋯" on the covers.
            Assert.DoesNotContain(home.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("more"));
            // Right-click opens the album's sheet without opening the album; the rest of the page closes it.
            Click(covers[1], MouseButton.Right);
            Assert.True(model.Home.IsSheetOpen); Assert.Same(model.Home.Favourites.Items[1], model.Home.SheetItem);
            Assert.Equal("Home", model.SelectedPage); Assert.True(sheet.IsHitTestVisible);
            Assert.Equal("Night", view.FindControl<TextBlock>("SheetTitle")!.Text);
            Assert.Equal(["Add at end", "Add as next", "Play now", "Play in room", "Add to playlist"], view.FindControl<StackPanel>("SheetActions")!.Children
                .OfType<Button>().Where(b => b.IsVisible).Select(b => b.Content));
            var scrim = view.FindControl<Border>("SheetScrim")!;
            var top = scrim.TranslatePoint(new Point(scrim.Bounds.Width / 2, 40), window)!.Value;
            window.MouseDown(top, MouseButton.Left); window.MouseUp(top, MouseButton.Left); Dispatcher.UIThread.RunJobs();
            Assert.False(model.Home.IsSheetOpen); Assert.False(sheet.IsHitTestVisible);
            // No play badge on the artwork any more.
            Assert.DoesNotContain(covers[0].GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>(), path => path.Data?.ToString()?.Contains("L 11,7") == true);
            // An album's tap opens it in Browse (without a server the shell then asks for one).
            var pages = new List<string>();
            model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(model.SelectedPage)) pages.Add(model.SelectedPage); };
            Click(covers[1].GetVisualDescendants().OfType<ArtworkView>().Single());
            Assert.Equal("Browse", pages[0]); Assert.Equal("Night", model.Browser.Title); Assert.False(model.Browser.CanBack);
            Assert.False(model.Home.IsSheetOpen);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(390)] [InlineData(650)]
    public async Task An_album_opened_from_home_goes_back_home_on_a_right_click_and_fills_a_phone_width(int width)
    {
        var album = new BrowseNode("tidal", "album:7", "Night", null, BrowseKind.Album, "Band", Playable: true);
        using var events = new FixtureEventStream();
        var model = new ShellViewModel(preferencesPath: Path.Combine(Path.GetTempPath(), "galdrun-home-" + Guid.NewGuid().ToString("N") + ".json"),
            clientFactory: (address, token) => new MultiroomClient(address, token, new FakeHttp((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/status" => FakeHttp.Json("""{"version":"0.1","core":{"connected":true,"connections":1,"zones":0,"rooms":0,"queuedEvents":0,"droppedEvents":0},"media":{},"library":{},"providers":[],"addIns":{},"events":{"subscribers":0,"held":0,"dropped":0}}"""),
                "/api/v1/events" => new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StreamContent(events) { Headers = { ContentType = new("text/event-stream") } } },
                var path when path.EndsWith("/browse", StringComparison.Ordinal) =>
                    BrowserTests.Reply(new BrowsePage([], new([new Track("tidal", "track:1", "One")], [], [], []), Node: album, Total: 1)),
                _ => FakeHttp.Json("[]"),
            }))));
        var view = new MainView(model, loadPreferences: false);
        var window = new Window { Width = width, Height = 844, Content = view };
        try
        {
            await model.ConnectCommand.ExecuteAsync(null);
            window.Show(); model.SelectedPage = "Home"; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            // Opened from a "See all" shelf, back returns to that shelf.
            model.Home.OpenShelf = model.Home.Favourites;
            model.Home.OpenCommand.Execute(HomeItem.From(new ProposalItem(1, new Album("tidal", "album:7", "Night", "Band"))));
            for (var i = 0; i < 100 && !model.Browser.IsAlbum; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Equal("Browse", model.SelectedPage); Assert.True(model.Browser.IsAlbum); Assert.False(model.Browser.CanBack);
            // On a phone the cover runs edge to edge, right under the header bar.
            var cover = view.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "AlbumHeader");
            var topLeft = cover.TranslatePoint(new Point(), window)!.Value;
            var header = view.FindControl<Button>("HamburgerButton")!;
            Assert.Equal(0, topLeft.X, 0.5); Assert.Equal(window.Bounds.Width, cover.Bounds.Width, 0.5);
            Assert.Equal(header.TranslatePoint(new Point(0, header.Bounds.Height), window)!.Value.Y, topLeft.Y, 0.5);
            var at = new Point(window.Bounds.Width / 2, topLeft.Y + 60);
            window.MouseDown(at, MouseButton.Right); window.MouseUp(at, MouseButton.Right); Dispatcher.UIThread.RunJobs();
            Assert.Equal("Home", model.SelectedPage); Assert.Same(model.Home.Favourites, model.Home.OpenShelf);
        }
        finally { window.Close(); await model.DisconnectAsync(); }
    }

    // Each shelf on its own: one slow or failing read leaves the others, and spins while it is read.
    [AvaloniaFact]
    public async Task Each_shelf_shows_as_soon_as_its_own_read_is_in_and_spins_until_then()
    {
        var favourites = new TaskCompletionSource<HttpResponseMessage>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) => r.RequestUri!.AbsolutePath switch
        {
            "/api/v1/favorites" => favourites.Task,
            "/api/v1/likes" => Task.FromResult(BrowserTests.Reply(new[] { new LikedItem(1, DateTimeOffset.UtcNow, new Track("local", "t:1", "Liked song")) })),
            _ => Task.FromResult(FakeHttp.Json("""{"error":"notFound","message":"no"}""", System.Net.HttpStatusCode.NotFound)),
        }));
        var home = new HomeViewModel(action => action(api, TestContext.Current.CancellationToken), () => "living");
        var refresh = home.RefreshAsync();
        for (var i = 0; i < 100 && home.Liked.IsLoading; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.Equal("Liked song", Assert.Single(home.Liked.Items).Title); Assert.False(home.Liked.IsLoading);
        Assert.True(home.Favourites.IsLoading); Assert.False(home.Favourites.ShowEmpty); // Spinning, no "none" text yet.
        favourites.SetResult(FakeHttp.Json("""{"error":"failed","message":"slow disk"}""", System.Net.HttpStatusCode.InternalServerError));
        await refresh;
        Assert.False(home.Favourites.IsLoading); Assert.True(home.Favourites.ShowEmpty);
        Assert.Single(home.Liked.Items); // Kept.
    }

    // A reconnect (after the phone slept) while Home shows: Reset empties it and no page change reads it again.
    [AvaloniaFact]
    public async Task A_reconnect_while_on_home_reads_home_again()
    {
        var reads = 0;
        var model = new ShellViewModel(preferencesPath: Path.Combine(Path.GetTempPath(), "galdrun-home-" + Guid.NewGuid().ToString("N") + ".json"),
            clientFactory: (address, token) => new MultiroomClient(address, token, new FakeHttp((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/status" => FakeHttp.Json("""{"version":"0.1","core":{"connected":true,"connections":1,"zones":0,"rooms":0,"queuedEvents":0,"droppedEvents":0},"media":{},"library":{},"providers":[],"addIns":{},"events":{"subscribers":0,"held":0,"dropped":0}}"""),
                "/api/v1/favorites" => Read(),
                _ => FakeHttp.Json("[]"),
            }))));
        HttpResponseMessage Read()
        {
            Interlocked.Increment(ref reads);
            return BrowserTests.Reply(new[] { new Favorite(1, DateTimeOffset.UtcNow, new Track("local", "t:1", "Kept song")) });
        }
        try
        {
            await model.ConnectCommand.ExecuteAsync(null);
            for (var i = 0; i < 100 && model.Home.Favourites.IsEmpty; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.Equal("Home", model.SelectedPage); Assert.Equal(1, reads);
            await model.ConnectCommand.ExecuteAsync(null); // Again, already on Home.
            for (var i = 0; i < 100 && model.Home.Favourites.IsEmpty; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.Equal(2, reads); Assert.Equal("Kept song", Assert.Single(model.Home.Favourites.Items).Title);
        }
        finally { await model.DisconnectAsync(); }
    }

    // A shelf is one cover high whatever it holds: dummy covers while read, its "none" text once empty, its covers;
    // its header ("See all" hidden, not removed, while empty) and so the shelves below it do not move either.
    [AvaloniaFact]
    public void A_shelf_keeps_its_height_loading_empty_or_filled()
    {
        var view = new MainView(loadPreferences: false);
        var model = (ShellViewModel)view.DataContext!;
        var window = new Window { Width = 390, Height = 844, Content = view };
        try
        {
            window.Show(); model.SelectedPage = "Home"; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Grid Row() => view.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "ShelfRow" && g.DataContext == model.Home.Favourites);
            double Height() { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); return Row().Bounds.Height; }
            double Shelf() => ((Visual)Row().GetVisualParent()!).Bounds.Height;
            var shelf = Shelf();
            var empty = Height();
            Assert.True(model.Home.Favourites.ShowEmpty);
            model.Home.Favourites.IsLoading = true;
            Assert.True(model.Home.Favourites.ShowDummies); Assert.False(model.Home.Favourites.ShowEmpty);
            Assert.Equal(empty, Height());
            Assert.True(Row().GetVisualDescendants().OfType<StackPanel>().Single(p => p.Classes.Contains("dummies")).IsEffectivelyVisible);
            model.Home.Favourites.Set([HomeItem.From(new Favorite(1, DateTimeOffset.UtcNow, new Track("local", "t:1", "Song")))]);
            model.Home.Favourites.IsLoading = false;
            Assert.False(model.Home.Favourites.ShowDummies);
            Assert.Equal(empty, Height());
            Assert.Equal(shelf, Shelf());
            Assert.Equal(120, empty);
        }
        finally { window.Close(); }
    }
}
