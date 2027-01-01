using System.Net; using System.Net.Sockets; using System.Text; using System.Text.Json;
using Avalonia.Controls; using Avalonia.Headless.XUnit; using Avalonia.Threading; using Avalonia.VisualTree;
using Multiroom.App.Api;
namespace Multiroom.App.Tests;
// What goes wrong only through the whole shell, a real connection or two requests at once: the bug review of 2026-12-24.
public sealed class RegressionTests
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;
    const string Status = """{"version":"0.1","core":{"connected":true,"connections":1,"zones":1,"rooms":1,"queuedEvents":0,"droppedEvents":0},"media":{},"library":{},"providers":[],"addIns":{},"events":{"subscribers":0,"held":0,"dropped":0}}""";
    static async Task Pump(int ms) { var end = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < end) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); } }
    static async Task Until(Func<bool> f, int ms = 4000) { var end = DateTime.UtcNow.AddMilliseconds(ms); while (!f() && DateTime.UtcNow < end) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); } }
    static HttpResponseMessage Events() { var c = new StreamContent(new FixtureEventStream()); c.Headers.ContentType = new("text/event-stream"); return new(HttpStatusCode.OK) { Content = c }; }
    static async Task<(ShellViewModel, List<string>)> Shell(Func<HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage?>> answer)
    {
        var sent = new List<string>();
        var model = new ShellViewModel(preferencesPath: Path.Combine(Path.GetTempPath(), "galdrun-regression-" + Guid.NewGuid().ToString("N"), "s.json"),
            clientFactory: (a, t) => new MultiroomClient(a, t, new FakeHttp(async (r, ct) =>
            {
                var body = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
                var path = r.RequestUri!.AbsolutePath;
                if (r.Method != HttpMethod.Get) lock (sent) sent.Add($"{r.Method} {path} {body}".Trim());
                if (await answer(r, body, ct) is { } reply) return reply;
                return path switch
                {
                    "/api/v1/events" => Events(), "/api/v1/status" => FakeHttp.Json(Status),
                    "/api/v1/zones" => BrowserTests.Reply(PlaybackTests.Snapshot().Zones), "/api/v1/rooms" => BrowserTests.Reply(new[] { ClientDetailTests.Room() }),
                    _ when r.Method == HttpMethod.Get => FakeHttp.Json("[]"), _ => FakeHttp.Json("{}")
                };
            })));
        model.Address = "http://fake:4725";
        await model.ConnectCommand.ExecuteAsync(null); await Until(() => model.Playback.HasZone);
        Assert.True(model.Connected); Assert.True(model.Playback.HasZone);
        return (model, sent);
    }

    static (TcpListener, Uri) Raw(Func<string, NetworkStream, Task> serve)
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        _ = Task.Run(async () => { while (true) { TcpClient c; try { c = await l.AcceptTcpClientAsync(); } catch { return; }
            _ = Task.Run(async () => { using (c) { var s = c.GetStream(); var r = new StreamReader(s); var line = await r.ReadLineAsync() ?? ""; while (await r.ReadLineAsync() is { Length: > 0 }) { } await serve(line, s); } }); } });
        return (l, new Uri($"http://127.0.0.1:{((IPEndPoint)l.LocalEndpoint).Port}"));
    }
    static Task Send(NetworkStream s, string text) => s.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();
    static string Ok(string body, int? length = null) => $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\nContent-Length: {length ?? Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}";
    [Fact]
    public async Task A_cut_body_does_not_end_the_refresh_loop()
    {
        var cut = 1; var zones = 0;
        var (l, uri) = Raw(async (line, s) =>
        {
            if (line.Contains("/events")) { await Send(s, "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\n\r\n"); for (var i = 0; i < 40; i++) { await Send(s, $"event: queue.changed\ndata: {{}}\n\n"); await Task.Delay(100); } }
            else if (line.Contains("/zones")) { zones++; if (Interlocked.Exchange(ref cut, 0) == 1) await Send(s, Ok("[", 500)); else await Send(s, Ok("[]")); }
            else await Send(s, Ok("[]"));
        });
        var session = new ControllerSession(new MultiroomClient(uri.AbsoluteUri)); var changed = 0; var online = false;
        session.PlaybackChanged += _ => changed++; session.ConnectionChanged += o => online = o;
        session.Start(); await Task.Delay(2500, Ct);

        var dispose = await Record.ExceptionAsync(async () => await session.DisposeAsync());

        l.Stop();
        Assert.True(changed > 0); Assert.Null(dispose);
    }
    [Fact]
    public async Task A_cut_body_is_reported_as_a_failed_request()
    {
        var (l, uri) = Raw((line, s) => Send(s, Ok("[", 500)));
        using var api = new MultiroomClient(uri.AbsoluteUri);
        var e = await Record.ExceptionAsync(() => api.ZonesAsync(Ct)); l.Stop();

        Assert.True(e is ApiException or HttpRequestException, e?.GetType().ToString());
    }
    [AvaloniaFact]
    public async Task A_shell_command_does_not_throw_on_a_cut_body()
    {
        var (m, _) = await Shell(async (r, b, ct) => r.RequestUri!.AbsolutePath.EndsWith("/play") || r.RequestUri.AbsolutePath.Contains("/transport") || r.RequestUri.AbsolutePath.EndsWith("/pause")
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Cut()) } : null);
        var e = await Record.ExceptionAsync(() => m.Playback.PlayPauseCommand.ExecuteAsync(null));
        await m.DisconnectAsync();
        Assert.Null(e);
    }
    sealed class Cut : MemoryStream { public override ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken c = default) => throw new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely."); public override Task<int> ReadAsync(byte[] b, int o, int c, CancellationToken t) => throw new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely."); }

    [AvaloniaFact]
    public async Task Play_now_still_plays_when_another_page_opens()
    {
        var gate = new TaskCompletionSource();
        var (m, sent) = await Shell(async (r, b, ct) => { if (r.RequestUri!.AbsolutePath.EndsWith("/queue/items")) { await gate.Task; return FakeHttp.Json("""{"zone":"living","items":[],"repeat":"off","shuffle":false,"transport":"stopped"}"""); } return null; });
        m.Home.OpenSheetCommand.Execute(HomeItem.Of(new Album("tidal", "album:1", "A")));
        var play = m.Home.PlayNowCommand.ExecuteAsync(null); await Pump(50);
        m.SelectedPage = "Now Playing"; gate.SetResult(); await play; await Pump(100);

        await m.DisconnectAsync();
        Assert.Contains(sent, s => s.Contains("play"));
    }
    [AvaloniaFact]
    public async Task Play_works_during_a_wifi_scan()
    {
        var (m, sent) = await Shell((r, b, ct) => Task.FromResult<HttpResponseMessage?>(b.Contains("etwork") && r.Method == HttpMethod.Post
            ? FakeHttp.Json("""{"answer":{"supported":true,"network":{"wifi":{"radios":[{"id":"r0","interface":"wlan0"}]}},"scan":{"pending":true}}}""") : null));
        m.Clients.OpenDetail("kitchen-1"); m.SelectedPage = "Client"; await Pump(100);
        m.Clients.Detail.OpenSectionCommand.Execute("Network"); await Pump(300);

        Assert.True(m.Clients.Detail.ScanWifiCommand.IsRunning);
        lock (sent) sent.Clear();
        _ = m.Playback.PlayPauseCommand.ExecuteAsync(null); await Pump(300);
        var n = string.Join("\n", sent.Where(s => !s.Contains("etworks"))); await m.DisconnectAsync();
        Assert.Contains("living", n);
    }
    [AvaloniaFact]
    public async Task A_pasted_qobuz_code_is_sent_while_the_sign_in_waits()
    {
        var (m, sent) = await Shell((r, b, ct) => Task.FromResult<HttpResponseMessage?>(r.RequestUri!.AbsolutePath switch
        {
            "/api/v1/providers/qobuz/login" when r.Method == HttpMethod.Post => FakeHttp.Json($"{{\"authorizeUrl\":\"https://example.test/\",\"expiresAt\":\"{DateTimeOffset.Now.AddMinutes(10):O}\"}}"),
            "/api/v1/providers/qobuz/login" => FakeHttp.Json("""{"id":"qobuz","state":"authRequired"}"""), _ => null }));
        m.SelectedPage = "Providers"; await Pump(200);
        m.ProviderSettings.OpenSectionCommand.Execute("Qobuz"); await Pump(50);
        _ = m.ProviderSettings.QobuzSignInCommand.ExecuteAsync(null); await Pump(200);
        m.ProviderSettings.QobuzCode = "code"; _ = m.ProviderSettings.QobuzCompleteCommand.ExecuteAsync(null);
        _ = m.Playback.PlayPauseCommand.ExecuteAsync(null); await Pump(300);
        var before = sent.ToArray(); await m.DisconnectAsync();
        Assert.Contains(before, s => s.Contains("login/complete"));
    }
    static RoomView RoomB => JsonSerializer.Deserialize<RoomView>(JsonSerializer.Serialize(ClientDetailTests.Room(), MultiroomClient.Json).Replace("kitchen-1", "bath-1").Replace("Kitchen", "Bath").Replace("\"outputLatencyMs\":20", "\"outputLatencyMs\":0").Replace("\"preampDb\":-2", "\"preampDb\":-9"), MultiroomClient.Json)!;
    [AvaloniaFact]
    public async Task Another_client_shows_and_changes_its_own_latency()
    {
        var sent = new List<string>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (r, ct) => { var b = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct); if (r.Method != HttpMethod.Get) sent.Add($"{r.Method} {r.RequestUri!.AbsolutePath} {b}"); return FakeHttp.Json("{}"); }));
        var clients = new ClientsViewModel(a => a(api, Ct), () => null); clients.Apply(new([], [ClientDetailTests.Room(), RoomB])); clients.DetailShown = true;
        clients.OpenDetail("kitchen-1"); var d = clients.Detail;
        for (var i = 0; i < 30; i++) d.LatencyStepCommand.Execute("1"); // 20 -> 50, still waiting to be sent
        clients.OpenDetail("bath-1"); var shown = d.OutputLatencyMs;
        d.LatencyStepCommand.Execute("1"); await Pump(900);

        Assert.Equal(0, shown);
        Assert.Contains(sent, s => s.Contains("kitchen-1") && s.Contains("\"outputLatencyMs\":50"));
        Assert.Contains(sent, s => s.Contains("bath-1") && s.Contains("\"outputLatencyMs\":1}"));
        Assert.Equal(2, sent.Count);
    }
    [AvaloniaFact]
    public async Task Another_client_shows_its_own_equalizer()
    {
        var sent = new List<string>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (r, ct) => { var b = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct); if (r.Method != HttpMethod.Get) sent.Add($"{r.Method} {r.RequestUri!.AbsolutePath} {b}"); return FakeHttp.Json("{}"); }));
        var clients = new ClientsViewModel(a => a(api, Ct), () => null); clients.Apply(new([], [ClientDetailTests.Room(), RoomB])); clients.DetailShown = true;
        clients.OpenDetail("kitchen-1"); var d = clients.Detail; d.Eq.AutoPreamp = false; d.Eq.PreampDb = -4; await Pump(800);
        clients.OpenDetail("bath-1"); var shown = d.Eq.PreampDb; d.Eq.Enabled = true; await Pump(800);

        Assert.Equal(-9, shown);
    }
    [AvaloniaFact]
    public async Task A_late_answer_stays_in_its_own_chat()
    {
        var gate = new TaskCompletionSource();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (r, ct) =>
        {
            if (r.RequestUri!.AbsolutePath.EndsWith("/ai/commands")) { await gate.Task; return FakeHttp.Json("""{"reply":"answer for A"}"""); }
            return r.RequestUri.AbsolutePath.EndsWith("/ai/chats/b") ? FakeHttp.Json("""{"turns":[{"text":"b?","reply":"b!"}]}""") : FakeHttp.Json("[]");
        }));
        var a = new AssistantViewModel(() => api, () => "living"); a.NewChatCommand.Execute(null);
        a.Input = "question A"; var send = a.SendCommand.ExecuteAsync(null); a.Back();
        a.NewChatCommand.Execute(null);
        gate.SetResult(); await send; await Pump(50);

        Assert.Empty(a.Lines);
    }
    [AvaloniaFact]
    public async Task Browse_left_while_loading_loads_on_return()
    {
        var gate = new TaskCompletionSource(); var reads = 0;
        var (m, _) = await Shell(async (r, b, ct) => { if (r.RequestUri!.AbsolutePath.EndsWith("/browse")) { reads++; await gate.Task.WaitAsync(ct); return BrowserTests.Reply(new BrowsePage([new("local", "album:1", "A")], new([], [], [], []))); } return null; });
        m.SelectedPage = "Browse"; _ = m.Browser.OpenNodeAsync(new("local", "albums"), "Albums"); await Pump(100);
        m.SelectedPage = "Now Playing"; await Pump(100); gate.SetResult(); m.GoBack(); await Pump(600);

        await m.DisconnectAsync();
        Assert.NotEmpty(m.Browser.Items);
    }
    [Fact]
    public async Task A_silent_dead_stream_is_noticed()
    {
        var states = new List<bool>(); var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var (l, uri) = Raw(async (line, s) => { await Send(s, "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\n\r\n: ping\n\n"); await Task.Delay(Timeout.Infinite, Ct); });
        using var api = new MultiroomClient(uri.AbsoluteUri);
        try { await new EventStream(api) { Silence = TimeSpan.FromMilliseconds(300) }.RunAsync(_ => Task.CompletedTask, c => { states.Add(c); return Task.CompletedTask; }, stop.Token); } catch (OperationCanceledException) { }
        l.Stop();
        Assert.True(states.Count > 1 && !states[1] && states.Count > 2 || states.Contains(false) && states.Count > 2);
    }
    // As Android's: closed while a read waits, it throws something that is no network error.
    sealed class ThrowsWhenClosed : FixtureEventStream
    {
        protected override void Dispose(bool disposing) { base.Dispose(disposing); throw new InvalidOperationException("Unbalanced enter/exit"); }
    }
    static HttpResponseMessage BadEvents() { var c = new StreamContent(new ThrowsWhenClosed()); c.Headers.ContentType = new("text/event-stream"); return new(HttpStatusCode.OK) { Content = c }; }
    [Fact]
    public async Task A_stream_that_fails_to_close_is_made_anew()
    {
        var opened = 0; using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((_, _) => { if (++opened == 3) stop.Cancel(); return Task.FromResult(BadEvents()); }));
        try { await new EventStream(api) { Silence = TimeSpan.FromMilliseconds(50) }.RunAsync(_ => Task.CompletedTask, _ => Task.CompletedTask, stop.Token, TimeSpan.Zero); } catch (OperationCanceledException) { }
        Assert.Equal(3, opened);
    }
    [AvaloniaFact]
    public async Task Connecting_again_survives_a_stream_that_fails_to_close()
    {
        var (m, _) = await Shell((r, b, ct) => Task.FromResult(r.RequestUri!.AbsolutePath == "/api/v1/events" ? BadEvents() : null));
        Assert.True(m.HasSession);
        await m.ConnectCommand.ExecuteAsync(null); await Pump(100);
        Assert.True(m.HasSession); m.SelectedPage = "Playlists"; await Pump(100);
        Assert.Equal("Playlists", m.SelectedPage); // Without a session every request opened Servers.
        await m.DisconnectAsync();
    }
    [Fact]
    public void A_playing_book_is_named()
    {
        var q = JsonSerializer.Deserialize<QueueState>("""{"zone":"living","items":[{"id":1,"item":{"kind":"group","title":"Der Hobbit","artist":"Tolkien","type":"audiobook","parts":[]}}],"repeat":"off","shuffle":false,"transport":"playing","current":1,"positionMs":61000,"durationMs":3600000,"part":{"index":6,"count":20,"title":"Chapter 7"}}""", MultiroomClient.Json)!;
        var p = new PlaybackViewModel(_ => Task.CompletedTask); p.Apply(new([new("living", Queue: q)], []));

        Assert.Equal("Der Hobbit", p.Title);
        p.Apply(new([new("living", Queue: q with { PositionMs = 60_000, DurationMs = 7_200_000, Part = new(6, 20, "Riddles") })], []));
        Assert.Equal("Tolkien · chapter 7 of 20: Riddles", p.Subtitle); Assert.Equal(7200, p.TrackLengthSeconds); Assert.True(p.CanScrub);
    }
    // Its start is the whole book's: back is the server's, a chapter.
    [Fact]
    public async Task Previous_in_a_book_does_not_start_it_over()
    {
        var sent = new List<string>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) => { sent.Add(r.RequestUri!.AbsolutePath); return Task.FromResult(FakeHttp.Json("{}")); }));
        var p = new PlaybackViewModel(a => a(api, Ct));
        p.Apply(new([new("living", Queue: new("living", [new(1, new MediaGroup("Book"))], RepeatMode.Off, false, QueueTransport.Paused, 1, PositionMs: 60_000, DurationMs: 7_200_000))], []));
        await p.TransportCommand.ExecuteAsync("previous");
        Assert.Equal(["/api/v1/zones/living/previous"], sent);
    }
    [AvaloniaFact]
    public async Task Unsaved_zone_setup_ticks_are_dropped()
    {
        var (m, _) = await Shell((r, b, ct) => Task.FromResult<HttpResponseMessage?>(null));
        m.SelectedPage = "Zone Setup"; var c = m.Playback.Membership[0]; var was = c.Assigned; c.Assigned = !was;
        m.GoBack(); await Pump(50); m.SelectedPage = "Zone Setup"; await Pump(200);
        var now = m.Playback.Membership[0].Assigned; await m.DisconnectAsync();
        Assert.Equal(was, now);
    }
    [AvaloniaFact]
    public async Task A_failed_manual_address_keeps_the_working_connection()
    {
        var (m, _) = await Shell((r, b, ct) => r.RequestUri!.Host == "bad" ? throw new HttpRequestException("gone") : Task.FromResult<HttpResponseMessage?>(null));
        m.SelectedPage = "Server"; m.Address = "http://bad:4725"; await m.ConnectCommand.ExecuteAsync(null); await Pump(1500);

        var ok = m.Connected; await m.DisconnectAsync(); Assert.True(ok);
    }
    [AvaloniaFact]
    public async Task Library_note_goes_after_a_server_restart()
    {
        var m = new ShellViewModel(preferencesPath: Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        m.LibraryProgress(new(1000, 10, 0, 0, 50)); m.LibraryProgress(new(1001, 11, 0, 1, 50)); Assert.True(m.HasInfo);
        for (var p = 0; p < 20; p++) m.LibraryProgress(new(1000, 0, 0, 0, p)); // restarted: 20 whole passes, nothing waiting
        await Task.CompletedTask; Assert.False(m.HasInfo);
    }
    [AvaloniaFact]
    public void Recent_searches_survive_a_language_change()
    {
        Loc.Use("en"); var s = new SearchViewModel(_ => Task.CompletedTask); s.Recent = new Dictionary<string, IReadOnlyList<string>> { [s.Kind.Label] = ["abba"] };
        Assert.True(s.HasRecent); try { Loc.Use("de"); Assert.True(s.HasRecent); } finally { Loc.Use("en"); }
    }
    [AvaloniaFact]
    public async Task A_pending_volume_goes_to_its_own_zone_with_its_own_value()
    {
        var gate = new TaskCompletionSource(); var first = true;
        var (m, sent) = await Shell(async (r, b, ct) => { if (r.Method == HttpMethod.Patch || r.Method == HttpMethod.Put) if (first) { first = false; await gate.Task; return BrowserTests.Reply(new ZoneView("living", new(Volume: 0.5))); } else return BrowserTests.Reply(new ZoneView("living", new(Volume: 0.5))); return null; });
        m.Playback.Apply(PlaybackTests.Snapshot() with { Zones = [.. PlaybackTests.Snapshot().Zones.Select(z => z with { Desired = new(Volume: z.Zone == "living" ? 0.4 : 0.9) })] });
        m.Playback.SelectedZone = "living"; m.Playback.ZoneVolume = 30; await Pump(50); m.Playback.ZoneVolume = 20; m.Playback.SelectedZone = "kitchen"; await Pump(50);
        gate.SetResult(); await Pump(200); await m.DisconnectAsync();
        Assert.DoesNotContain(sent, s => s.Contains("living") && s.Contains("0.9"));
        Assert.Contains(sent, s => s.Contains("living") && s.Contains("0.2"));
    }
    [AvaloniaFact]
    public async Task Next_goes_to_the_zone_it_was_pressed_in()
    {
        var gate = new TaskCompletionSource(); var first = true;
        var (m, sent) = await Shell(async (r, b, ct) => { if (r.Method == HttpMethod.Patch && first) { first = false; await gate.Task; return BrowserTests.Reply(new ZoneView("living", new(Volume: 0.5))); } return null; });
        m.Playback.Apply(PlaybackTests.Snapshot() with { Zones = [.. PlaybackTests.Snapshot().Zones.Select(z => z with { Desired = new(Volume: 0.4) })] });
        m.Playback.SelectedZone = "living"; m.Playback.ZoneVolume = 30; await Pump(50); _ = m.Playback.TransportCommand.ExecuteAsync("next"); await Pump(20); m.Playback.SelectedZone = "kitchen"; await Pump(20);
        gate.SetResult(); await Pump(200); var all = sent.ToArray(); await m.DisconnectAsync();
        Assert.Contains(all, s => s.Contains("living/next"));
    }
    [AvaloniaFact]
    public async Task An_album_of_100_tracks_loads_them_all()
    {
        var reads = new List<string>(); var tracks = Enumerable.Range(1, 100).Select(i => new Track("local", "track:" + i, "T" + i)).ToArray();
        var node = new BrowseNode("local", "book:7", "Long book", Kind: BrowseKind.Album, Playable: true);
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) =>
        {
            if (r.RequestUri!.AbsolutePath.EndsWith("/items/status")) return Task.FromResult(BrowserTests.Reply(new[] { new ItemStatus(LikeKind.Album, "local", "book:7", false, false) }));
            reads.Add(r.RequestUri.Query); var o = int.Parse(System.Web.HttpUtility.ParseQueryString(r.RequestUri.Query)["offset"]!);
            return Task.FromResult(BrowserTests.Reply(new BrowsePage([], new([.. tracks.Skip(o).Take(60)], [], [], []), Node: node, Total: 100)));
        }));
        var vm = BrowserTests.Browser(api); var view = new BrowserView { DataContext = vm }; var w = new Window { Width = 390, Height = 844, Content = view }; w.Show();
        await vm.OpenNodeAsync(new("local", "book:7"), "Long book"); await Pump(200);
        var page = view.FindControl<BrowseList>("AlbumPage")!; page.Scroll.Offset = new(0, page.Scroll.Extent.Height); await Pump(500); page.Scroll.Offset = new(0, page.Scroll.Extent.Height); await Pump(300);
 w.Close();
        Assert.Equal(100, vm.AlbumTracks.Count); Assert.False(vm.HasMore);
    }
    [AvaloniaFact]
    public async Task Play_now_plays_when_the_page_stays()
    {
        var (m, sent) = await Shell(async (r, b, ct) => { if (r.RequestUri!.AbsolutePath.EndsWith("/queue/items")) { await Task.Delay(100, ct); return FakeHttp.Json("""{"zone":"living","items":[],"repeat":"off","shuffle":false,"transport":"stopped"}"""); } return null; });
        m.Home.OpenSheetCommand.Execute(HomeItem.Of(new Album("tidal", "album:1", "A"))); await m.Home.PlayNowCommand.ExecuteAsync(null); await m.DisconnectAsync();
 Assert.Contains(sent, s => s.Contains("play"));
    }
}
