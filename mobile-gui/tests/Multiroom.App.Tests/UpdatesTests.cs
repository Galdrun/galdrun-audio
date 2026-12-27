using System.Net;
using Avalonia.Headless.XUnit;
using Multiroom.App.Api;

namespace Multiroom.App.Tests;

public sealed class UpdatesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_server_and_each_online_client_show_their_state_and_update_after_a_second_tap()
    {
        var sent = new List<string>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) =>
        {
            var path = r.RequestUri!.AbsolutePath;
            if (r.Method == HttpMethod.Post) { sent.Add($"POST {path}"); return Task.FromResult(FakeHttp.Json("""{"client":"c3","version":"0.1.0","target":"linux-armv7","supported":true,"latest":"v0.2.0","available":true,"updating":true}""")); }
            return Task.FromResult(path switch
            {
                "/api/v1/server/update" => FakeHttp.Json("""{"version":"0.1.0+afa29f0","coreVersion":"0.1.0","target":"windows-x64","supported":true,"available":false,"updating":false}"""),
                "/api/v1/clients/updates" => FakeHttp.Json("""[{"client":"c3","version":"0.1.0","target":"linux-armv7","supported":true,"latest":"v0.2.0","available":true,"trial":false,"updating":false},{"client":"pc","version":"0.1.0","target":"windows-x64","supported":false,"reason":"no package for this device","available":false,"updating":false}]"""),
                _ => FakeHttp.Json("""{"error":"notFound","message":"no"}""", HttpStatusCode.NotFound),
            });
        }));
        var updates = new UpdatesViewModel(a => a(api, Ct), () => api, id => id == "c3" ? "Kitchen" : id);
        await updates.LoadAsync();
        Assert.Equal(["Galdrun server", "Kitchen", "pc"], updates.Rows.Select(r => r.Title));
        var server = updates.Rows[0];
        Assert.Equal("v0.1.0 · core v0.1.0", server.Detail); Assert.Equal("Up to date", server.State); Assert.False(server.CanUpdate);
        var kitchen = updates.Rows[1];
        Assert.Equal("v0.2.0 available", kitchen.State); Assert.True(kitchen.CanUpdate);
        Assert.Equal("no package for this device", updates.Rows[2].State); Assert.False(updates.Rows[2].CanUpdate);
        Assert.Equal(1, updates.Available); // The menu's badge.

        await server.UpdateCommand.ExecuteAsync(null); Assert.Empty(sent); // Greyed: nothing to update.
        await kitchen.UpdateCommand.ExecuteAsync(null); Assert.Empty(sent); Assert.Equal("Sure?", kitchen.UpdateLabel);
        await kitchen.UpdateCommand.ExecuteAsync(null);
        Assert.Equal(["POST /api/v1/rooms/c3/update"], sent);
        Assert.True(kitchen.Updating); Assert.False(kitchen.CanUpdate); Assert.Equal("Updating…", kitchen.State);
        Assert.Equal(0, updates.Available); Assert.False(updates.HasAvailable);
    }

    // On connect the updates are read for the menu's badge; the first time since the app started that any is there,
    // a note says so, and only once.
    [AvaloniaFact]
    public async Task Updates_available_are_said_once_after_the_app_starts()
    {
        using var events = new FixtureEventStream();
        var model = new ShellViewModel(preferencesPath: Path.Combine(Path.GetTempPath(), "galdrun-updates-" + Guid.NewGuid().ToString("N") + ".json"),
            clientFactory: (address, token) => new MultiroomClient(address, token, new FakeHttp((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/status" => FakeHttp.Json("""{"version":"0.1","core":{"connected":true,"connections":1,"zones":0,"rooms":0,"queuedEvents":0,"droppedEvents":0},"media":{},"library":{},"providers":[],"addIns":{},"events":{"subscribers":0,"held":0,"dropped":0}}"""),
                "/api/v1/events" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(events) { Headers = { ContentType = new("text/event-stream") } } },
                "/api/v1/server/update" => FakeHttp.Json("""{"version":"0.1.0","target":"windows-x64","supported":true,"latest":"v0.2.0","available":true,"updating":false}"""),
                "/api/v1/clients/updates" => FakeHttp.Json("""[{"client":"c3","version":"0.1.0","target":"linux-armv7","supported":true,"latest":"v0.2.0","available":true,"updating":false}]"""),
                _ => FakeHttp.Json("[]"),
            }))));
        try
        {
            await model.ConnectCommand.ExecuteAsync(null);
            for (var i = 0; i < 200 && !model.ShowNotice; i++) { await Task.Delay(10, Ct); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); }
            Assert.True(model.ShowNotice); Assert.Equal("Updates available.", model.Notice);
            model.ShowNotice = false;
            await model.ConnectCommand.ExecuteAsync(null); // Connected again (the phone slept): not said again.
            await Task.Delay(200, Ct); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.False(model.ShowNotice); Assert.Equal(2, model.Updates.Available);
        }
        finally { await model.DisconnectAsync(); }
    }

    // A group per device: its client and kernel lines together. A room here the server could not ask (deep sleep)
    // still shows, with the version the core last heard and nothing to update.
    [Fact]
    public async Task Each_device_is_one_group_and_a_room_in_deep_sleep_shows_too()
    {
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) => Task.FromResult(r.RequestUri!.AbsolutePath switch
        {
            "/api/v1/clients/updates" => FakeHttp.Json("""[{"client":"c2","version":"0.2.0","target":"linux-armv6","supported":true,"latest":"v0.2.0","available":false,"updating":false,"kernel":{"version":"6.12.112","target":"raumfeld-connector2","supported":true,"latest":"v6.12.112.1","available":true}}]"""),
            "/api/v1/clients/discovered" => FakeHttp.Json("""{"clients":[{"client":"USB / DAC","address":"10.0.0.74","controlPort":1,"protocolVersion":1,"present":false,"lastSeenMsAgo":1,"firstSeenMsAgo":1,"beacons":1,"connected":false,"clientVersion":"0.1.0","server":"core"}],"forgotten":0}"""),
            _ => FakeHttp.Json("""{"error":"notFound","message":"no"}""", HttpStatusCode.NotFound),
        })));
        var clients = new ClientsViewModel(a => a(api, Ct), () => api);
        var asleep = ClientsTests.Room();
        clients.Apply(new([], [asleep with { Name = "Kitchen", Actual = asleep.Actual! with { Connected = false, PowerState = "sleep" } }]));
        var updates = new UpdatesViewModel(a => a(api, Ct), () => api, id => id == "c2" ? "Living room" : id, rooms: clients);
        await updates.LoadAsync();
        Assert.Equal([("Living room", new[] { "Galdrun client", "Kernel" }), ("Kitchen", new[] { "Galdrun client" })],
            updates.Groups.Select(g => (g.Main.Title, g.Lines.Select(l => l.Kind).ToArray())));
        var kitchen = updates.Groups[1].Lines[0];
        Assert.Equal(("v0.1.0", "In deep sleep: Update wakes it first", false, true), (kitchen.Detail, kitchen.State, kitchen.CanUpdate, kitchen.CanPress));
        Assert.Equal(1, updates.Available); // The kernel only.
    }

    // UPnP devices never show, whether their client answers or not.
    [Fact]
    public async Task Upnp_devices_are_not_listed()
    {
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) => Task.FromResult(r.RequestUri!.AbsolutePath switch
        {
            "/api/v1/clients/updates" => FakeHttp.Json("""[{"client":"c2","version":"0.2.0","supported":true,"available":false},{"client":"speaker","version":"0.1.0","supported":true,"latest":"v0.2.0","available":true}]"""),
            "/api/v1/upnp/rooms" => FakeHttp.Json("""{"supported":true,"rooms":[{"client":"speaker","udn":"uuid:one","name":"Büro"},{"client":"USB / DAC","udn":"uuid:two","name":"Bad"}]}"""),
            _ => FakeHttp.Json("""{"error":"notFound","message":"no"}""", HttpStatusCode.NotFound),
        })));
        var clients = new ClientsViewModel(a => a(api, Ct), () => api);
        var silent = ClientsTests.Room();
        clients.Apply(new([], [silent with { Actual = silent.Actual! with { Connected = false } }]));
        var updates = new UpdatesViewModel(a => a(api, Ct), () => api, id => id, rooms: clients);
        await updates.LoadAsync();
        Assert.Equal("c2", Assert.Single(updates.Rows).Client); Assert.Equal(0, updates.Available);
    }

    // Update on a device in deep sleep wakes it (the server can), reads again until it answers, then updates it.
    [Fact]
    public async Task Update_on_a_device_in_deep_sleep_wakes_it_and_then_updates_it()
    {
        var sent = new List<string>();
        var awake = false;
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) =>
        {
            var path = r.RequestUri!.AbsolutePath;
            if (r.Method == HttpMethod.Post)
            {
                sent.Add($"POST {path}");
                if (path.EndsWith("/wake", StringComparison.Ordinal)) { awake = true; return Task.FromResult(FakeHttp.Json("{}")); }
                return Task.FromResult(FakeHttp.Json("""{"client":"USB / DAC","version":"0.1.0","target":"linux-armv7","supported":true,"latest":"v0.2.0","available":true,"updating":true}"""));
            }
            return Task.FromResult(path switch
            {
                "/api/v1/clients/updates" => FakeHttp.Json(awake
                    ? """[{"client":"USB / DAC","version":"0.1.0","target":"linux-armv7","supported":true,"latest":"v0.2.0","available":true,"updating":false}]""" : "[]"),
                "/api/v1/clients/discovered" => FakeHttp.Json("""{"clients":[],"forgotten":0}"""),
                _ => FakeHttp.Json("""{"error":"notFound","message":"no"}""", HttpStatusCode.NotFound),
            });
        }));
        var clients = new ClientsViewModel(a => a(api, Ct), () => api);
        var asleep = ClientsTests.Room();
        clients.Apply(new([], [asleep with { Name = "Kitchen", Actual = asleep.Actual! with { Connected = false, PowerState = "sleep" } }]));
        var updates = new UpdatesViewModel(a => a(api, Ct), () => api, id => id, rooms: clients) { WakePoll = TimeSpan.FromMilliseconds(10) };
        await updates.LoadAsync();
        var kitchen = Assert.Single(updates.Rows);
        Assert.True(kitchen.CanPress); Assert.False(kitchen.CanUpdate); Assert.Equal(0, updates.Available); // No badge for a sleeper.
        Assert.Equal("In deep sleep: Update wakes it first", kitchen.State);

        await kitchen.UpdateCommand.ExecuteAsync(null); Assert.Empty(sent); // Asks first.
        await kitchen.UpdateCommand.ExecuteAsync(null);
        Assert.Equal(["POST /api/v1/rooms/USB%20%2F%20DAC/wake", "POST /api/v1/rooms/USB%20%2F%20DAC/update"], sent);
        Assert.True(kitchen.Updating); Assert.False(kitchen.WakeFirst); Assert.Equal("Updating…", kitchen.State);
    }

    // A name unknown at the first read (on connect, before the rooms) is set at the next; while the page shows, a room
    // waking (or connecting, dropping) reads the updates again.
    [Fact]
    public async Task Names_follow_the_rooms_and_a_room_waking_reads_again()
    {
        var reads = 0;
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) => Task.FromResult(r.RequestUri!.AbsolutePath switch
        {
            "/api/v1/clients/updates" => Count(FakeHttp.Json("""[{"client":"c2","version":"0.2.0","target":"linux-armv6","supported":true,"latest":"v0.2.0","available":false,"updating":false}]""")),
            _ => FakeHttp.Json("""{"error":"notFound","message":"no"}""", HttpStatusCode.NotFound),
        })));
        HttpResponseMessage Count(HttpResponseMessage answer) { Interlocked.Increment(ref reads); return answer; }
        var names = new Dictionary<string, string>();
        var updates = new UpdatesViewModel(a => a(api, Ct), () => api, id => names.GetValueOrDefault(id, id));
        await updates.LoadAsync();
        Assert.Equal("c2", updates.Groups[0].Main.Title);
        names["c2"] = "Living room";
        await updates.LoadAsync();
        Assert.Equal("Living room", updates.Groups[0].Main.Title);

        var room = ClientsTests.Room();
        var asleep = room with { Actual = room.Actual! with { Connected = false, PowerState = "sleep" } };
        updates.SetShown(true);
        updates.ApplyRooms([asleep]); updates.ApplyRooms([asleep]);
        Assert.Equal(2, reads); // Nothing changed.
        updates.ApplyRooms([room]); // Awake and connected.
        for (var i = 0; i < 100 && reads < 3; i++) await Task.Delay(10, Ct);
        Assert.Equal(3, reads);
    }

    // Check for updates: the server lists its releases again (POST updates/check), then everything is read anew.
    [Fact]
    public async Task Check_for_updates_asks_the_server_to_look_again_and_reads_anew()
    {
        var calls = new List<string>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) =>
        {
            calls.Add($"{r.Method} {r.RequestUri!.AbsolutePath}");
            return Task.FromResult(r.RequestUri!.AbsolutePath switch
            {
                "/api/v1/updates/check" => new HttpResponseMessage(HttpStatusCode.NoContent),
                "/api/v1/clients/updates" => FakeHttp.Json("[]"),
                _ => FakeHttp.Json("""{"error":"notFound","message":"no"}""", HttpStatusCode.NotFound),
            });
        }));
        var updates = new UpdatesViewModel(a => a(api, Ct), () => api, id => id);
        await updates.CheckCommand.ExecuteAsync(null);
        Assert.Equal("POST /api/v1/updates/check", calls[0]);
        Assert.Contains("GET /api/v1/clients/updates", calls.Skip(1));
        Assert.False(updates.IsChecking);
    }

    // Check for updates wakes the rooms in deep sleep, so the server can ask them too, and lasts until they answer.
    [Fact]
    public async Task Check_for_updates_wakes_the_rooms_in_deep_sleep_and_waits_for_them()
    {
        var sent = new List<string>();
        var awake = false;
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) =>
        {
            var path = r.RequestUri!.AbsolutePath;
            if (r.Method == HttpMethod.Post)
            {
                sent.Add($"POST {path}");
                awake |= path.EndsWith("/wake", StringComparison.Ordinal);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            return Task.FromResult(path switch
            {
                "/api/v1/clients/updates" => FakeHttp.Json(awake
                    ? """[{"client":"USB / DAC","version":"0.1.0","target":"linux-armv7","supported":true,"latest":"v0.2.0","available":true,"updating":false}]""" : "[]"),
                "/api/v1/clients/discovered" => FakeHttp.Json("""{"clients":[],"forgotten":0}"""),
                _ => FakeHttp.Json("""{"error":"notFound","message":"no"}""", HttpStatusCode.NotFound),
            });
        }));
        var clients = new ClientsViewModel(a => a(api, Ct), () => api);
        var asleep = ClientsTests.Room();
        clients.Apply(new([], [asleep with { Name = "Kitchen", Actual = asleep.Actual! with { Connected = false, PowerState = "sleep" } }]));
        var updates = new UpdatesViewModel(a => a(api, Ct), () => api, id => id, rooms: clients) { WakePoll = TimeSpan.FromMilliseconds(10) };
        await updates.LoadAsync();
        Assert.True(Assert.Single(updates.Rows).WakeFirst);

        await updates.CheckCommand.ExecuteAsync(null);
        Assert.Equal(["POST /api/v1/updates/check", "POST /api/v1/rooms/USB%20%2F%20DAC/wake"], sent); // Woken, not updated.
        var kitchen = Assert.Single(updates.Rows);
        Assert.False(kitchen.WakeFirst); Assert.True(kitchen.CanUpdate); Assert.Equal("v0.2.0 available", kitchen.State);
        Assert.Equal(1, updates.Available);
        Assert.False(updates.IsChecking);
    }

    [Fact]
    public async Task An_appliance_shows_its_kernel_as_its_own_row_and_updates_it_through_kernel_update()
    {
        var sent = new List<string>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) =>
        {
            var path = r.RequestUri!.AbsolutePath;
            if (r.Method == HttpMethod.Post) { sent.Add($"POST {path}"); return Task.FromResult(FakeHttp.Json("""{"client":"c2","version":"0.2.0","target":"linux-armv6","supported":true,"available":false,"updating":true,"kernel":{"version":"6.12.112","target":"raumfeld-connector2","supported":true,"latest":"v6.12.112.1","available":true,"trial":false}}""")); }
            return Task.FromResult(path switch
            {
                "/api/v1/clients/updates" => FakeHttp.Json("""[{"client":"c2","version":"0.2.0","target":"linux-armv6","supported":true,"latest":"v0.2.0","available":false,"trial":false,"updating":false,"kernel":{"version":"6.12.112","target":"raumfeld-connector2","supported":true,"latest":"v6.12.112.1","available":true,"trial":false,"error":null}}]"""),
                _ => FakeHttp.Json("""{"error":"notFound","message":"no"}""", HttpStatusCode.NotFound),
            });
        }));
        var updates = new UpdatesViewModel(a => a(api, Ct), () => api, id => id == "c2" ? "Living room" : id);
        await updates.LoadAsync();
        Assert.Equal(["Living room", "Living room kernel"], updates.Rows.Select(r => r.Title));
        var kernel = updates.Rows[1];
        Assert.Equal("6.12.112", kernel.Detail);
        Assert.Equal("v6.12.112.1 available", kernel.State); Assert.True(kernel.CanUpdate);
        Assert.Equal("Up to date", updates.Rows[0].State);
        Assert.Equal(1, updates.Available);

        await kernel.UpdateCommand.ExecuteAsync(null);
        await kernel.UpdateCommand.ExecuteAsync(null);
        Assert.Equal(["POST /api/v1/rooms/c2/kernel-update"], sent);
        Assert.True(kernel.Updating); Assert.Equal("Updating…", kernel.State);
    }
}
