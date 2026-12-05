using System.Net;
using System.Text.Json;
using Multiroom.App.Api;

namespace Multiroom.App.Tests;

public sealed class ClientsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    internal static RoomView Room() => JsonSerializer.Deserialize<RoomView>("""
        {"client":"USB / DAC","desired":{"zone":"living","audioControl":"bitPerfect","volume":0.8,"muted":false,"outputLatencyMs":20,"effectiveVolume":0.4,"effectiveMuted":true,"grouped":true},
        "actual":{"client":"USB / DAC","connected":true,"member":true,"zone":"living","device":"USB DAC","capabilities":{"formats":[{"sampleRate":48000}]},
        "settings":{"volume":0.4,"muted":true,"audioControl":"bitPerfect","driftCorrection":false,"outputLatencyMs":20},
        "plan":{"bitPerfect":false,"reason":"core reason EXACT","outputFormat":{"sampleRate":48000},"driftCorrected":false},
        "system":{"networkLink":"wifi","wifiRssiDbm":-60,"machineModel":"Raumfeld Connector"},"address":"10.0.0.9","powerState":"on",
        "sync":{"driftPpm":-3.25,"offsetUs":12.5},"bufferedMs":120,"playback":{"underruns":2,"ageMs":40},"rejoins":1,"audioDevices":{"selected":"usb"}}}
        """, MultiroomClient.Json)!;
    private const string Discovered = """
        {"clients":[{"client":"USB / DAC","address":"10.0.0.9","controlPort":1,"protocolVersion":1,"present":true,"lastSeenMsAgo":1,"firstSeenMsAgo":1,"beacons":1,"connected":true,"clientVersion":"1.2.3","server":"core"},
        {"client":"spare","address":"10.0.0.7","controlPort":1,"protocolVersion":1,"present":true,"lastSeenMsAgo":1,"firstSeenMsAgo":1,"beacons":1,"connected":false,"server":"other-core","name":"Attic"},
        {"client":"gone","address":"10.0.0.8","controlPort":1,"protocolVersion":1,"present":false,"lastSeenMsAgo":1,"firstSeenMsAgo":1,"beacons":1,"connected":false,"server":""}],"forgotten":2}
        """;

    [Fact]
    public async Task Rooms_and_heard_clients_are_joined_by_id_with_their_state()
    {
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) =>
        {
            Assert.Equal("/api/v1/clients/discovered", r.RequestUri!.AbsolutePath);
            return Task.FromResult(FakeHttp.Json(Discovered));
        }));
        var vm = new ClientsViewModel(a => a(api, Ct), () => api);
        vm.Apply(new([], [Room() with { Name = "Kitchen" }]));
        var kitchen = Assert.Single(vm.Clients);
        Assert.Equal("Kitchen", kitchen.Name); Assert.True(kitchen.HasRoom); Assert.Equal(80, kitchen.Room!.Volume);
        Assert.Equal("Raumfeld Connector · USB / DAC", kitchen.Detail);

        await vm.ReadDiscoveredAsync();
        Assert.Equal(["Attic", "gone", "Kitchen"], vm.Clients.Select(c => c.Name));
        Assert.Same(kitchen, vm.Clients[2]); // kept, not rebuilt
        Assert.Equal("10.0.0.9 · v1.2.3", kitchen.Address);
        Assert.Equal(["attached here", "on", "not bit-perfect", "WLAN -60 dBm"], kitchen.Chips.Select(c => c.Text));
        Assert.True(kitchen.Attached); Assert.False(kitchen.CanForget); Assert.Equal("Detach", kitchen.AttachLabel);
        var attic = vm.Clients[0];
        Assert.Equal("elsewhere", attic.State); Assert.Equal("attached to other-core", attic.Chips[0].Text); Assert.False(attic.HasRoom);
        Assert.True(attic.CanAttach); Assert.False(attic.CanForget);
        var gone = vm.Clients[1];
        Assert.Equal("unattached", gone.Chips[0].Text); Assert.False(gone.CanAttach); Assert.True(gone.CanForget);
    }

    [Fact]
    public async Task Discovery_failure_is_quiet()
    {
        var calls = 0;
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((_, _) =>
        {
            calls++;
            return Task.FromResult(FakeHttp.Json("{\"error\":\"notConnected\",\"message\":\"no core\"}", HttpStatusCode.ServiceUnavailable));
        }));
        var vm = new ClientsViewModel(_ => throw new InvalidOperationException("not through the page's requests"), () => api);
        await vm.ReadDiscoveredAsync();
        Assert.Equal(1, calls); Assert.True(vm.IsEmpty);
    }

    [Fact]
    public async Task Taking_over_a_client_and_forgetting_need_a_second_tap()
    {
        var sent = new List<string>(); var attached = false;
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) =>
        {
            if (r.Method == HttpMethod.Get)
                return Task.FromResult(FakeHttp.Json(attached ? Discovered.Replace("\"connected\":false,\"server\":\"other-core\"", "\"connected\":true,\"server\":\"core\"", StringComparison.Ordinal) : Discovered));
            sent.Add($"{r.Method} {r.RequestUri!.AbsolutePath}");
            attached |= r.RequestUri.AbsolutePath.EndsWith("/attach", StringComparison.Ordinal);
            return Task.FromResult(r.Method == HttpMethod.Delete ? new HttpResponseMessage(HttpStatusCode.NoContent) : FakeHttp.Json("{}"));
        }));
        var vm = new ClientsViewModel(a => a(api, Ct), () => api);
        await vm.ReadDiscoveredAsync();
        var attic = vm.Clients.Single(c => c.Id == "spare");
        await attic.ToggleAttachCommand.ExecuteAsync(null);
        Assert.Empty(sent); Assert.Equal("Take over?", attic.AttachLabel);
        await attic.ToggleAttachCommand.ExecuteAsync(null);
        Assert.Equal(["POST /api/v1/clients/spare/attach"], sent);
        Assert.Equal("here", attic.State); Assert.Equal("Detach", attic.AttachLabel);

        var gone = vm.Clients.Single(c => c.Id == "gone");
        await gone.ForgetCommand.ExecuteAsync(null);
        Assert.Single(sent); Assert.True(gone.ConfirmForget);
        await gone.ForgetCommand.ExecuteAsync(null);
        Assert.Equal("DELETE /api/v1/rooms/gone", sent[^1]); Assert.False(gone.ConfirmForget);
    }

    [Fact]
    public async Task Diagnostics_uses_only_outward_status_rooms_and_zones()
    {
        var paths = new List<string>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) =>
        {
            var path = r.RequestUri!.AbsolutePath; paths.Add(path);
            return Task.FromResult(path.EndsWith("zones", StringComparison.Ordinal) ? FakeHttp.Json("[]") :
                path.EndsWith("rooms", StringComparison.Ordinal) ? BrowserTests.Reply(new[] { Room() }) : FakeHttp.Json("""
                {"version":"server-v","core":{"connected":true,"version":"core-v","connections":2,"zones":1,"rooms":1,"queuedEvents":3,"droppedEvents":4},
                "media":{"reachability":"reachable"},"library":{"indexer":{"queueDepth":5}},"providers":[{"id":"fourth","state":"ready","detail":"ready"}],
                "addIns":{"registered":[{"id":"library","state":"ready"}]},"events":{"subscribers":1,"held":2,"dropped":3}}
                """));
        }));
        var vm = new ClientsViewModel(a => a(api, Ct), () => api); await vm.RefreshDiagnosticsAsync();
        Assert.Equal(new[] { "/api/v1/zones", "/api/v1/rooms", "/api/v1/status" }, paths);
        foreach (var value in new[] { "server-v", "core-v", "queueDepth: 5", "fourth", "id: library", "reachable", "3 dropped", "USB / DAC" }) Assert.Contains(value, vm.Diagnostics);
    }
}
