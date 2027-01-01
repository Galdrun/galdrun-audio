using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Multiroom.App.Api;

namespace Multiroom.App.Tests;

// The demo: a made-up home that answers as a server would, with nothing of it kept.
public sealed class DemoTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string NotAvailable = Loc.T("Demo.NotAvailable");

    private static async Task Until(Func<bool> done, string what = "")
    {
        for (var i = 0; i < 400 && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10, Ct); }
        Assert.True(done(), what);
    }
    private static async IAsyncEnumerable<DiscoveredServer> NoServers(TimeSpan _, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    { await Task.Delay(20, ct); yield break; }
    private static ShellViewModel Shell(string path) => new(NoServers, path);
    private static string NewPath() => Path.Combine(Path.GetTempPath(), "galdrun-demo-" + Guid.NewGuid().ToString("N"), "settings.json");

    [AvaloniaFact]
    public async Task It_is_offered_when_no_server_is_found_and_leaves_nothing_behind()
    {
        var path = NewPath();
        var model = Shell(path); model.SplashTime = TimeSpan.FromMilliseconds(50);
        var view = new MainView(model, loadPreferences: false);
        var window = new Window { Width = 390, Height = 844, Content = view };
        try
        {
            window.Show(); await model.InitializeAsync();
            var offered = view.FindControl<Button>("DemoButton")!;
            await Until(() => offered.IsEffectivelyVisible, "not offered");
            offered.Command!.Execute(null);
            await Until(() => model.IsDemo && model.IsHome && model.Playback.HasZone, "not started");
            Assert.False(model.IsConnecting); Assert.Equal("", model.Error);
            Assert.True(view.FindControl<Border>("DemoBar")!.IsEffectivelyVisible);
            Assert.DoesNotContain(model.Providers, p => p.Id is "tidal" or "qobuz");

            model.PlayNowKeepsQueue = true; model.OfflineRooms = OfflineRooms.No; model.Playback.ChangeZoneCommand.Execute("next");
            Assert.False(File.Exists(path));
            view.FindControl<Button>("LeaveDemoButton")!.Command!.Execute(null);
            await Until(() => !model.IsDemo && model.IsServers, "not left");
            Assert.False(model.HasSession); Assert.False(model.PlayNowKeepsQueue); Assert.Equal(OfflineRooms.GreyedOut, model.OfflineRooms);
            Assert.Null(model.Playback.PreferredZone); Assert.False(File.Exists(path)); Assert.False(model.GoBack());
            Assert.True(view.FindControl<Button>("ServersDemoButton")!.IsEffectivelyVisible);
        }
        finally { await model.DisconnectAsync(); window.Close(); }
    }

    // Every page, every section of Settings and Providers, and every room's page with its sections: shown without an
    // error, and nothing on the way is refused aloud.
    [AvaloniaFact]
    public async Task Every_page_opens()
    {
        var model = Shell(NewPath());
        var view = new MainView(model, loadPreferences: false);
        var window = new Window { Width = 390, Height = 844, Content = view };
        async Task Settle(string where)
        {
            await Task.Delay(30, Ct);
            await Until(() => !model.IsBusy, where);
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.True(model.Error == "", $"{where}: {model.Error}");
        }
        try
        {
            window.Show();
            await model.StartDemoCommand.ExecuteAsync(null);
            await Until(() => model.Playback.HasZone);
            foreach (var page in model.Pages.Except(["Servers", "Server", "Client"]))
            {
                model.NavigateCommand.Execute(page); await Settle(page);
                var sectioned = page switch { "Settings" => model.Settings, "Providers" => (SectionedViewModel)model.ProviderSettings, _ => null };
                foreach (var section in sectioned?.Sections.ToArray() ?? [])
                { sectioned!.OpenSectionCommand.Execute(section.Key); await Settle($"{page}/{section.Key}"); sectioned.Section = null; }
            }
            model.SelectedPage = "Clients";
            await Until(() => model.Clients.Clients.Count == 5, "clients");
            foreach (var room in model.Clients.Clients.ToArray())
            {
                room.OpenCommand.Execute(null); await Until(() => model.IsClient, room.Name); await Settle(room.Name);
                foreach (var section in model.Clients.Detail.Sections.ToArray())
                { model.Clients.Detail.OpenSectionCommand.Execute(section.Key); await Settle($"{room.Name}/{section.Key}"); model.Clients.Detail.Section = null; }
                model.SelectedPage = "Clients";
            }
        }
        finally { await model.DisconnectAsync(); window.Close(); }
    }

    private static async Task<(MultiroomClient Api, string Zone)> ServerAsync()
    {
        var api = new MultiroomClient(DemoServer.Address, handler: new DemoServer());
        return (api, (await api.ZonesAsync(Ct))[0].Zone);
    }
    private static async Task<QueueState> QueueAsync(MultiroomClient api, string zone) => (await api.ZonesAsync(Ct)).Single(z => z.Zone == zone).Queue!;

    [Fact]
    public async Task It_plays_skips_seeks_and_pauses()
    {
        var (api, zone) = await ServerAsync(); using var _ = api;
        var album = (await api.BrowseAsync("local", "albums", 0, null, null, null, Ct)).Nodes[0];
        await api.QueueAsync(zone, new(Node: new(album.ProviderId, album.NodeId), Replace: true), Ct);
        await api.TransportAsync(zone, "play", null, Ct);
        var queue = await QueueAsync(api, zone);
        Assert.Equal((QueueTransport.Playing, 5), (queue.Transport, queue.Items.Count)); Assert.Equal(queue.Items[0].Id, queue.Current);
        await api.TransportAsync(zone, "next", null, Ct);
        await api.SeekAsync(zone, queue.Items[1].Id, 60_000, Ct);
        await Task.Delay(50, Ct);
        queue = await QueueAsync(api, zone);
        Assert.Equal(queue.Items[1].Id, queue.Current); Assert.InRange(queue.PositionMs!.Value, 60_001, 65_000); // It moves on.
        // A track that ends is followed by the next.
        await api.SeekAsync(zone, queue.Items[1].Id, queue.DurationMs!.Value, Ct);
        for (var i = 0; i < 300 && (queue = await QueueAsync(api, zone)).Current == queue.Items[1].Id; i++) await Task.Delay(10, Ct);
        Assert.Equal(queue.Items[2].Id, queue.Current);
        await api.TransportAsync(zone, "pause", null, Ct);
        var paused = (await QueueAsync(api, zone)).PositionMs; await Task.Delay(30, Ct);
        Assert.Equal(paused, (await QueueAsync(api, zone)).PositionMs);
        await api.RemoveQueueAsync(zone, queue.Items[2].Id, Ct);
        await api.MoveQueueAsync(zone, queue.Items[0].Id, 3, Ct);
        Assert.Equal([queue.Items[1].Id, queue.Items[3].Id, queue.Items[4].Id, queue.Items[0].Id], (await QueueAsync(api, zone)).Items.Select(i => i.Id));
    }

    [Fact]
    public async Task Rooms_are_grouped_taken_out_and_set()
    {
        var (api, zone) = await ServerAsync(); using var _ = api;
        var rooms = await api.RoomsAsync(Ct);
        Assert.Equal(5, rooms.Count); Assert.Single(rooms, r => r.Actual?.Connected != true);
        await api.SetClientsAsync(zone, [rooms[0].Client, rooms[2].Client], Ct);
        rooms = await api.RoomsAsync(Ct); var zones = await api.ZonesAsync(Ct);
        Assert.Equal(zone, rooms[2].Desired.Zone); Assert.NotEqual(zone, rooms[1].Desired.Zone);
        Assert.Equal(zones.Select(z => z.Zone).Order(), rooms.Select(r => r.Desired.Zone!).Distinct().Order()); // None without a room.
        Assert.Equal($"{rooms[0].Name} + {rooms[2].Name}", zones.Single(z => z.Zone == zone).Name);
        await api.SetRoomVolumeAsync(rooms[0].Client, .7, Ct);
        Assert.Equal(.7, (await api.RoomsAsync(Ct))[0].Desired.Volume);
        // A zone is as loud as its loudest room, and its rooms keep their distance.
        var quieter = .7 - rooms[2].Desired.Volume!.Value;
        Assert.Equal(.7, (await api.ZonesAsync(Ct)).Single(z => z.Zone == zone).Desired!.Volume);
        foreach (var volume in new[] { .5, 0, .6 }) Assert.Equal(volume, (await api.SetZoneVolumeAsync(zone, volume, null, Ct)).Desired!.Volume!.Value, 6);
        Assert.Equal(.6 - quieter, (await api.RoomsAsync(Ct))[2].Desired.Volume!.Value, 6);
    }

    [Fact]
    public async Task Music_is_found_kept_and_listed()
    {
        var (api, zone) = await ServerAsync(); using var _ = api;
        var track = Assert.Single((await api.SearchAsync("perigee", 0, "tracks", "music", null, Ct)).Items.Tracks);
        var item = new ItemRef(LikeKind.Track, track.ProviderId, track.ProviderItemId);
        Assert.False((await api.ItemStatusesAsync([item], Ct))[0].Favorite);
        var favorite = await api.AddFavoriteAsync(track, null, Ct);
        Assert.True((await api.ItemStatusesAsync([item], Ct))[0].Favorite);
        await api.RemoveFavoriteAsync(favorite.Id, Ct);
        Assert.DoesNotContain(await api.FavoritesAsync(Ct), f => f.Id == favorite.Id);
        var list = await api.CreatePlaylistAsync("Mine", Ct);
        await api.AddEntriesAsync(list.Id, [track], Ct);
        await api.AddEntriesAsync(list.Id, (await api.StationsAsync(Ct))[0].Station, Ct);
        Assert.Equal(2, (await api.EntriesAsync(list.Id, Ct)).Count); Assert.Equal(2, (await api.PlaylistsAsync(Ct)).Single(p => p.Id == list.Id).Count);
        await api.QueueAsync(zone, new(Playlist: list.Id, Replace: true), Ct);
        Assert.Equal(2, (await QueueAsync(api, zone)).Items.Count);
        Assert.Equal("alreadyExists", (await Assert.ThrowsAsync<ApiException>(() => api.SaveQueueAsync(zone, "Mine", false, Ct))).Code);
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], (await api.ArtworkAsync(track.ArtworkId!, "tiny", Ct))[..4]);
    }

    [Fact]
    public async Task The_assistant_gives_an_example_and_a_servers_work_is_refused()
    {
        var (api, _) = await ServerAsync(); using var __ = api;
        var answer = await api.CommandAsync(new { text = "play jazz", conversationId = "c1" }, Ct);
        Assert.Equal(Loc.T("Demo.Answer"), answer!.Value.GetProperty("reply").GetString());
        Assert.Equal(1, (await api.JsonAsync("ai/chats", Ct)).GetArrayLength());
        foreach (var refused in new Func<Task>[] { () => api.ExportBackupAsync(["playlists"], Ct), () => api.DiagnosticsAsync(Ct),
            () => api.SendJsonAsync(HttpMethod.Post, "server/update", null, Ct), () => api.SendJsonAsync(HttpMethod.Post, "providers/tidal/login", null, Ct),
            () => api.SendJsonAsync(HttpMethod.Post, "library/folders", new { type = "local", path = "/x" }, Ct), () => api.AttachClientAsync("x", Ct) })
            Assert.Equal(NotAvailable, (await Assert.ThrowsAsync<ApiException>(refused)).Message);
    }

    [Fact]
    public async Task Changes_come_as_events()
    {
        var (api, zone) = await ServerAsync();
        await using var session = new ControllerSession(api);
        var states = new System.Collections.Concurrent.ConcurrentQueue<PlaybackSnapshot>();
        session.PlaybackChanged += states.Enqueue; session.Start();
        for (var i = 0; i < 300 && states.IsEmpty; i++) await Task.Delay(10, Ct);
        await api.TransportAsync(zone, "pause", null, Ct);
        for (var i = 0; i < 300 && states.LastOrDefault()?.Zones[0].Queue!.Transport != QueueTransport.Paused; i++) await Task.Delay(10, Ct);
        Assert.Equal(QueueTransport.Paused, states.Last().Zones[0].Queue!.Transport);
    }
}
