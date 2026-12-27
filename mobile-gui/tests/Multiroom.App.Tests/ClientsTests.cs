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
        Assert.Equal("Connected", kitchen.ReachLabel); // The row's LED.
        var attic = vm.Clients[0];
        Assert.Equal("elsewhere", attic.State); Assert.Equal("attached to other-core", attic.Chips[0].Text); Assert.False(attic.HasRoom);
        Assert.True(attic.CanAttach); Assert.False(attic.CanForget); Assert.Equal("Reachable, not connected here", attic.ReachLabel);
        var gone = vm.Clients[1];
        Assert.Equal("unattached", gone.Chips[0].Text); Assert.False(gone.CanAttach); Assert.True(gone.CanForget); Assert.Equal("Not reachable", gone.ReachLabel);
    }

    // A client's page has Updates: its own and its kernel's version and Update, the Updates page's rows linked by
    // client id, read when the section opens.
    [Fact]
    public async Task A_clients_updates_section_shows_its_version_and_kernel_with_their_updates()
    {
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) => Task.FromResult(r.RequestUri!.AbsolutePath switch
        {
            "/api/v1/clients/discovered" => FakeHttp.Json(Discovered),
            "/api/v1/clients/updates" => FakeHttp.Json("""[{"client":"USB / DAC","version":"1.2.3","target":"linux-armv6","supported":true,"latest":"v1.2.4","available":true,"updating":false,"kernel":{"version":"6.12.112","target":"raumfeld-connector2","supported":true,"latest":"v6.12.112","available":false}}]"""),
            _ => FakeHttp.Json("""{"error":"notFound","message":"no"}""", HttpStatusCode.NotFound),
        })));
        var vm = new ClientsViewModel(a => a(api, Ct), () => api);
        vm.Apply(new([], [Room() with { Name = "Kitchen" }]));
        await vm.ReadDiscoveredAsync();
        var kitchen = vm.Clients.Single(c => c.Name == "Kitchen");
        vm.Updates = new UpdatesViewModel(a => a(api, Ct), () => api, id => id);
        vm.OpenDetail(kitchen.Id); vm.DetailShown = true;
        var detail = vm.Detail;
        Assert.Null(kitchen.Update);
        Assert.Equal("The client's and the kernel's version", detail.Sections.Single(s => s.Key == ClientDetailViewModel.Updates).Summary);

        detail.OpenSectionCommand.Execute(ClientDetailViewModel.Updates);
        for (var i = 0; i < 100 && detail.IsSectionLoading; i++) await Task.Delay(10, Ct);
        Assert.Same(kitchen, detail.Row);
        Assert.Equal(("Galdrun client", "v1.2.3", "v1.2.4 available", true), (kitchen.Update!.Kind, kitchen.Update.Detail, kitchen.Update.State, kitchen.Update.CanUpdate));
        Assert.Equal(("Kernel", "6.12.112", "Up to date", false),
            (kitchen.KernelUpdate!.Kind, kitchen.KernelUpdate.Detail, kitchen.KernelUpdate.State, kitchen.KernelUpdate.CanUpdate));
        Assert.Equal("v1.2.3 · kernel 6.12.112 · update available",
            detail.Sections.Single(s => s.Key == ClientDetailViewModel.Updates).Summary);
        Assert.Null(vm.Clients.Single(c => c.Name == "Attic").Update); // Not online: not asked.
    }

    // One switched off is listed, inactive, its page only its Active switch; on again, its room and sections are back.
    [Fact]
    public async Task An_inactive_client_can_only_be_switched_on_again()
    {
        var active = false; var sent = new List<string>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (r, ct) =>
        {
            if (r.Method == HttpMethod.Get)
                return FakeHttp.Json($$"""{"clients":[{"client":"USB / DAC","address":"10.0.0.9","present":true,"connected":false,"server":"core","attachedHere":true,"name":"Kitchen","active":{{(active ? "true" : "false")}}}],"forgotten":0}""");
            var body = await r.Content!.ReadAsStringAsync(ct);
            if (body.Contains("setActive", StringComparison.Ordinal)) { sent.Add(body); active = true; }
            return FakeHttp.Json($$$"""{"client":"USB / DAC","answer":{"active":{{{(active ? "true" : "false")}}}}}""");
        }));
        var vm = new ClientsViewModel(a => a(api, Ct), () => api);
        vm.Apply(new([], [Room() with { Name = "Kitchen" }]));
        vm.OpenDetail("USB / DAC"); vm.DetailShown = true;
        vm.Detail.OpenSectionCommand.Execute(ClientDetailViewModel.Device);
        vm.Apply(new([], [])); // Switched off: the server hides its room.
        await vm.ReadDiscoveredAsync();
        var row = Assert.Single(vm.Clients); var detail = vm.Detail;
        Assert.True(row.Inactive); Assert.Equal(["inactive"], row.Chips.Select(c => c.Text)); Assert.Equal("inactive", row.ReachLabel);
        Assert.False(row.CanAttach); Assert.False(row.CanForget); Assert.False(row.HasRoom);
        Assert.True(detail.IsInactive); Assert.True(detail.IsOverview); Assert.Empty(detail.Sections); Assert.False(detail.HasOfflineNote);
        Assert.False(detail.ClientActive); Assert.Empty(sent);

        detail.ClientActive = true;
        for (var i = 0; i < 100 && sent.Count == 0; i++) await Task.Delay(10, Ct);
        Assert.Contains("\"active\":true", Assert.Single(sent));
        vm.Apply(new([], [Room() with { Name = "Kitchen" }])); // Its room is back before the clients are read again.
        Assert.False(row.Inactive); Assert.False(detail.IsInactive); Assert.True(detail.ClientActive); Assert.NotEmpty(detail.Sections);
        Assert.Single(sent);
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

    // The server searches and runs the speaker's client; its row differs only in its UPnP badge and is removed while connected.
    [Fact]
    public async Task A_upnp_speaker_is_a_row_attached_as_any_client_labelled_and_removed()
    {
        var sent = new List<string>(); var added = false;
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (r, ct) =>
        {
            var path = r.RequestUri!.AbsolutePath;
            if (r.Method == HttpMethod.Get)
                return FakeHttp.Json(path switch
                {
                    "/api/v1/upnp/renderers" => $$"""[{"udn":"uuid:one","name":"Büro","model":"Raumfeld Stereo M","address":"10.0.0.7"},{"udn":"uuid:two","name":"Bad","address":"10.0.0.8"}]""",
                    "/api/v1/upnp/rooms" => added ? """{"supported":true,"rooms":[{"client":"USB / DAC","udn":"uuid:one","name":"Büro"}]}""" : """{"supported":true,"rooms":[]}""",
                    _ => added ? """{"clients":[{"client":"USB / DAC","address":"10.0.0.2","present":true,"connected":true,"server":"core","name":"Büro"}],"forgotten":0}"""
                        : """{"clients":[],"forgotten":0}""",
                });
            sent.Add($"{r.Method} {path} {(r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct))}");
            added = r.Method == HttpMethod.Post;
            return added ? FakeHttp.Json("{}", HttpStatusCode.Created) : new HttpResponseMessage(HttpStatusCode.NoContent);
        }));
        var vm = new ClientsViewModel(a => a(api, Ct), () => api);
        await vm.SearchSpeakersAsync();
        Assert.Equal(["Bad", "Büro"], vm.Clients.Select(c => c.Name));
        var speaker = vm.Clients[1];
        Assert.Equal(("Raumfeld Stereo M", "10.0.0.7", "Attach"), (speaker.Detail, speaker.Address, speaker.AttachLabel));
        Assert.Equal(["UPnP", "unattached"], speaker.Chips.Select(c => c.Text)); Assert.True(speaker.CanAttach); Assert.False(speaker.CanForget);
        await vm.SearchSpeakersAsync();
        Assert.Same(speaker, vm.Clients[1]); // not rebuilt under the finger
        await speaker.ToggleAttachCommand.ExecuteAsync(null);
        Assert.StartsWith("POST /api/v1/upnp/rooms ", Assert.Single(sent), StringComparison.Ordinal);
        Assert.Equal(["Bad", "Büro"], vm.Clients.Select(c => c.Name)); // the room's row in the speaker's place
        Assert.Equal(("USB / DAC", true, false), (vm.Clients[1].Id, vm.Clients[1].Attached, vm.Clients[1].IsSpeaker));
        await vm.SearchSpeakersAsync();
        Assert.Equal(2, vm.Clients.Count);

        var room = Room();
        vm.Apply(new([], [room with { Actual = room.Actual! with { Capabilities = JsonSerializer.Deserialize<JsonElement>("{\"unsynchronized\":true}"),
            Plan = room.Actual.Plan! with { BitPerfect = true } } }]));
        var row = vm.Clients.Single(c => c.Id == "USB / DAC");
        // Its page offers only what does something for a speaker.
        vm.OpenDetail(row.Id); var detail = vm.Detail;
        Assert.Equal([ClientDetailViewModel.Audio, ClientDetailViewModel.Equalizer, ClientDetailViewModel.Listening, ClientDetailViewModel.Diagnostics], detail.Sections.Select(s => s.Key));
        Assert.True(detail.IsUpnp); Assert.Empty(detail.AudioDevices); Assert.Null(detail.SelectedVolumeControl);
        Assert.False(detail.HasBuffer); Assert.False(detail.HasDriftCorrection);
        Assert.Equal("UPnP", row.Chips[0].Text); Assert.Contains("not bit-perfect", row.Chips.Select(c => c.Text));
        Assert.True(row.CanForget); // though connected
        await row.ForgetCommand.ExecuteAsync(null); await row.ForgetCommand.ExecuteAsync(null);
        Assert.Equal("DELETE /api/v1/upnp/rooms/USB%20%2F%20DAC ", sent[^1]);
        vm.Apply(new([], []));
        Assert.Equal(["uuid:two", "uuid:one"], vm.Clients.Select(c => c.Id)); // to be attached again
    }

    // UPnP devices come last whatever their name; the filter narrows the list only, and the spinner shows during the search.
    [Fact]
    public async Task The_list_has_upnp_devices_last_and_can_be_filtered()
    {
        var answer = new TaskCompletionSource<HttpResponseMessage>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) => r.RequestUri!.AbsolutePath switch
        {
            "/api/v1/upnp/renderers" => answer.Task,
            "/api/v1/upnp/rooms" => Task.FromResult(FakeHttp.Json("""{"supported":true,"rooms":[]}""")),
            _ => Task.FromResult(FakeHttp.Json("""{"clients":[],"forgotten":0}""")),
        }));
        var vm = new ClientsViewModel(a => a(api, Ct), () => api);
        vm.Filter = ClientsViewModel.Filters[2];
        Assert.True(vm.IsEmpty); Assert.Equal("No UPnP device found.", vm.EmptyText);
        var search = vm.SearchSpeakersAsync();
        for (var i = 0; i < 100 && !vm.IsSearching; i++) await Task.Delay(10, Ct);
        Assert.True(vm.ShowsSearching); Assert.False(vm.IsEmpty);
        vm.Filter = ClientsViewModel.Filters[1];
        Assert.False(vm.ShowsSearching);
        vm.Filter = ClientsViewModel.Filters[0];
        answer.SetResult(FakeHttp.Json("""[{"udn":"uuid:one","name":"Attic"}]""")); await search;
        Assert.False(vm.ShowsSearching);
        vm.Apply(new([], [Room() with { Name = "Kitchen" }]));
        Assert.Equal(["Kitchen", "Attic"], vm.Listed.Select(c => c.Name));
        vm.Filter = ClientsViewModel.Filters[1];
        Assert.Equal(["Kitchen"], vm.Listed.Select(c => c.Name));
        vm.Filter = ClientsViewModel.Filters[2];
        Assert.Equal(["Attic"], vm.Listed.Select(c => c.Name)); Assert.Equal(2, vm.Clients.Count);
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

}
