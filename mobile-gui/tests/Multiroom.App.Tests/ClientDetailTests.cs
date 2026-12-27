using System.Net;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Multiroom.App.Api;

namespace Multiroom.App.Tests;

public sealed class ClientDetailTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    internal static RoomView Room(bool connected = true) => JsonSerializer.Deserialize<RoomView>("""
        {"client":"kitchen-1","name":"Kitchen","user":"anna","desired":{"zone":"living","audioControl":"auto","volume":0.5,"muted":false,"maxVolumeDb":-6,"outputLatencyMs":20,
          "equalizer":{"enabled":false,"preampDb":-2,"bands":[{"type":"peak","frequencyHz":1000,"q":1,"gainDb":3}]}},
        "actual":{"client":"kitchen-1","connected":CONNECTED,"member":true,"zone":"living","bufferMs":2000,"bufferedMs":1500,"rejoins":2,
          "audioDevices":{"configured":"","selected":"hw:1","devices":[{"id":"hw:0","name":"Speaker"},{"id":"hw:1","name":"USB DAC","isDefault":true}]},
          "volumeControl":{"configured":"auto","effective":"hardware","normalization":false},
          "driftCorrection":{"mode":"auto","actuator":"resampling","requested":true,"active":true},
          "capabilities":{"accessMode":"exclusive","preferredSampleRate":48000,"formats":[{"sampleRate":48000,"sampleType":"int24","channels":2},{"sampleRate":22050,"sampleType":"int16","channels":2}],
            "hardwareVolume":{"available":true,"control":"PCM","steps":51,"minDb":-63.5,"maxDb":0,"hasMute":true},"hardwareClock":{"available":false}},
          "sync":{"driftPpm":1.3,"offsetUs":12,"appliedPpm":1.2},"playback":{"underruns":3},
          "plan":{"bitPerfect":true,"reason":"source format played as is","outputFormat":{"sampleRate":48000},"driftCorrected":false}}}
        """.Replace("CONNECTED", connected ? "true" : "false", StringComparison.Ordinal), MultiroomClient.Json)!;

    private static (ClientsViewModel Clients, List<string> Sent, MultiroomClient Api) Model(Func<HttpRequestMessage, HttpResponseMessage?>? answer = null)
    {
        var sent = new List<string>();
        var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (r, ct) =>
        {
            var body = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
            // The client's own settings are read by relayed get commands: reads, not changes.
            var read = r.Method == HttpMethod.Get || body.StartsWith("{\"command\":\"get", StringComparison.Ordinal);
            if (answer?.Invoke(r) is { } reply) { if (!read) sent.Add($"{r.Method} {r.RequestUri!.AbsolutePath} {body}".Trim()); return reply; }
            if (read) return FakeHttp.Json("{}");
            sent.Add($"{r.Method} {r.RequestUri!.AbsolutePath} {body}".Trim());
            return FakeHttp.Json("{}");
        }));
        var clients = new ClientsViewModel(a => a(api, Ct), () => null);
        clients.Detail.SendDelay = TimeSpan.Zero; clients.Detail.Eq.SendDelay = TimeSpan.Zero;
        clients.Apply(new([], [Room()]));
        clients.DetailShown = true; // As the shell sets it while the client page shows.
        return (clients, sent, api);
    }

    [Fact]
    public void A_tap_opens_the_client_with_its_header_and_sections()
    {
        var (clients, _, api) = Model(); using var _ = api;
        var opened = 0; clients.DetailRequested += () => opened++;
        clients.Clients[0].OpenCommand.Execute(null);
        var detail = clients.Detail;
        Assert.Equal(1, opened); Assert.Equal("kitchen-1", detail.Client); Assert.Equal("Kitchen", detail.Heading);
        Assert.Equal(["Audio", "Equalizer", "Sync & buffer", "Device", "Updates", "Network", "Bluetooth", "Listening", "Capabilities", "Diagnostics"], detail.Sections.Select(s => s.Key));
        Assert.Equal("System default (USB DAC) · Bit-perfect", detail.Sections[0].Summary);
        Assert.False(detail.CanForget);
        detail.OpenSectionCommand.Execute(ClientDetailViewModel.Audio);
        Assert.True(detail.IsAudio); Assert.Equal("Audio", detail.Heading);
        Assert.Equal(["", "hw:0", "hw:1"], detail.AudioDevices.Select(o => o.Value));
        Assert.Equal("→ Hardware", detail.VolumeControlNote); Assert.True(detail.HasNormalization); Assert.Equal(2000, detail.BufferMs); Assert.Equal("2.0 s", detail.BufferText.Replace(",", ".", StringComparison.Ordinal));
        Assert.Contains(detail.Figures, f => f.Label == "Underruns / rejoins" && f.Value == "3 / 2");
        // Capabilities: the same features for every client, marked where it has them; the formats as a grid.
        Assert.Equal([("Hardware volume", true), ("Hardware drift correction", false), ("Exclusive access", true)], detail.Features.Select(f => (f.Title, f.Available)));
        Assert.Contains("51 steps", detail.Features[0].Detail);
        Assert.Equal("22.05 kHz", detail.FormatRows[0].Rate.Replace(",", ".", StringComparison.Ordinal)); // Reported rates join the usual ones.
        var at48 = detail.FormatRows.Single(r => r.Rate == "48 kHz");
        Assert.True(at48.Preferred); Assert.Equal([false, true, false, false, false], at48.Types);
        Assert.All(detail.FormatRows.Where(r => r.Rate == "192 kHz").Single().Types, Assert.False);
        Assert.Equal("2 formats · stereo · preferred 48 kHz", detail.FormatNote);
        Assert.Contains(detail.PlaybackFacts, f => f.Label == "Plan" && f.Value == "source format played as is");
        Assert.Contains(detail.SettingRows, r => r.Setting == "Volume" && r.Desired == "50 %");
        // A snapshot keeps the page on the same client and section.
        clients.Apply(new([], [Room() with { Name = "Küche" }]));
        Assert.True(detail.IsAudio); Assert.Equal("Küche", detail.Row?.Name);
    }

    [Fact]
    public async Task A_refused_client_setting_says_why()
    {
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            { Content = new StringContent("{\"error\":\"unavailable\",\"message\":\"kitchen-1 is disabled\"}", System.Text.Encoding.UTF8, "application/json") })));
        var refused = await Assert.ThrowsAsync<ApiException>(() => api.ClientControlAsync("kitchen-1", "setCpu", new { mhz = 792 }, Ct));
        Assert.Equal("kitchen-1 is disabled", refused.Message);
        refused = await Assert.ThrowsAsync<ApiException>(() => api.ZonesAsync(Ct));
        Assert.StartsWith("The server or source", refused.Message);
    }

    [Fact]
    public async Task Each_setting_sends_only_itself()
    {
        var (clients, sent, api) = Model(); using var _ = api;
        clients.OpenDetail("kitchen-1");
        var detail = clients.Detail;
        Assert.Empty(sent); // Showing the room sends nothing.
        detail.SelectedAudioDevice = detail.AudioDevices[1];
        detail.SelectedVolumeControl = ClientDetailViewModel.VolumeControls[2];
        detail.Normalization = true;
        detail.SelectedDriftCorrection = ClientDetailViewModel.DriftCorrections[1];
        detail.SelectedAudioControl = ClientDetailViewModel.AudioControls[1];
        detail.BufferMs = 3000; // A slider in 500 ms steps; one off the steps goes to the nearest.
        detail.MaxVolumeDb = -10;
        detail.LatencyStepCommand.Execute("1"); // + : 1 ms on from 20.
        detail.Eq.Enabled = true;
        Assert.Equal([
            "PATCH /api/v1/rooms/kitchen-1 {\"audioDeviceId\":\"hw:0\"}",
            "PATCH /api/v1/rooms/kitchen-1 {\"volumeControl\":\"software\"}",
            "PATCH /api/v1/rooms/kitchen-1 {\"normalization\":true}",
            "PATCH /api/v1/rooms/kitchen-1 {\"driftCorrection\":\"resampling\"}",
            "PATCH /api/v1/rooms/kitchen-1 {\"audioControl\":\"bitPerfect\"}",
            "PATCH /api/v1/rooms/kitchen-1 {\"bufferMs\":3000}",
            "PATCH /api/v1/rooms/kitchen-1 {\"maxVolumeDb\":-10}",
            "PATCH /api/v1/rooms/kitchen-1 {\"outputLatencyMs\":21}",
        ], sent.Take(8));
        // The equalizer goes whole, its own bands and preamp kept, switched on.
        var eq = JsonDocument.Parse(sent[8][(sent[8].IndexOf('{'))..]).RootElement.GetProperty("equalizer");
        Assert.True(eq.GetProperty("enabled").GetBoolean()); Assert.Equal(-2, eq.GetProperty("preampDb").GetDouble());
        Assert.Equal(1000, eq.GetProperty("bands")[0].GetProperty("frequencyHz").GetInt32());
        detail.BufferMs = 2730;
        Assert.Equal("PATCH /api/v1/rooms/kitchen-1 {\"bufferMs\":2500}", sent[^1]);
        await Task.CompletedTask;
    }

    [Fact]
    public void The_equalizer_edits_basic_bands_with_automatic_headroom_profiles_and_advanced_bands()
    {
        var (clients, sent, api) = Model(r => r.Method == HttpMethod.Get && r.RequestUri!.AbsolutePath.EndsWith("/equalizer/profiles", StringComparison.Ordinal)
            ? FakeHttp.Json("[{\"name\":\"Flat\",\"builtIn\":true,\"preampDb\":0,\"bands\":[]},{\"name\":\"Mine\",\"builtIn\":false,\"preampDb\":-1,\"bands\":[{\"type\":\"lowShelf\",\"frequencyHz\":100,\"q\":0.7,\"gainDb\":3}]}]") : null);
        using var _ = api;
        clients.Apply(new([], [Room() with { Desired = Room().Desired with { Equalizer = null } }]));
        clients.OpenDetail("kitchen-1");
        var eq = clients.Detail.Eq;
        // None yet: the ten flat bands of Basic.
        Assert.Equal(10, eq.Bands.Count); Assert.True(eq.ShowBasic); Assert.False(eq.Enabled); Assert.Equal("Off", eq.Status);
        Assert.All(eq.Response, db => Assert.Equal(0, db, 3));
        eq.Bands[5].GainDb = 6; // 1 kHz up: the preamp takes the peak back to 0 dB.
        Assert.Equal(-6, eq.PreampDb, 1); Assert.False(eq.MayClip);
        Assert.True(eq.Response.Max() > 5.9);
        var sentEq = JsonDocument.Parse(sent[^1][(sent[^1].IndexOf('{'))..]).RootElement.GetProperty("equalizer");
        Assert.Equal(6, sentEq.GetProperty("bands")[5].GetProperty("gainDb").GetDouble());
        Assert.Equal(-6, sentEq.GetProperty("preampDb").GetDouble());
        // Advanced: a band more, of another type; Basic then shows them as another layout.
        eq.UseAdvancedCommand.Execute(null); eq.AddBandCommand.Execute(null);
        Assert.Equal(11, eq.Bands.Count);
        eq.Bands[10].Type = EqBand.Types.Single(t => t.Value == "highPass"); Assert.False(eq.Bands[10].UsesGain);
        eq.UseBasicCommand.Execute(null); Assert.True(eq.ShowOther);
        eq.ResetCommand.Execute(null); Assert.Equal(10, eq.Bands.Count); Assert.True(eq.ShowBasic); Assert.Equal(0, eq.PreampDb);
        // Profiles.
        clients.Detail.OpenSectionCommand.Execute(ClientDetailViewModel.Equalizer);
        Assert.Equal(["Flat", "Mine (own)"], eq.Profiles.Select(p => p.Label));
        // Applying one copies its bands and preamp; the equalizer stays off.
        eq.SelectedProfile = eq.Profiles[1];
        Assert.Null(eq.SelectedProfile);
        var applied = JsonDocument.Parse(sent[^1][(sent[^1].IndexOf('{'))..]).RootElement.GetProperty("equalizer");
        Assert.False(applied.GetProperty("enabled").GetBoolean());
        Assert.Equal(-1, applied.GetProperty("preampDb").GetDouble());
        Assert.Equal("lowShelf", applied.GetProperty("bands")[0].GetProperty("type").GetString());
        Assert.True(eq.IsAdvanced);
    }

    [Fact]
    public void Diagnostics_follow_the_system_metrics_event_with_cpu_memory_and_temperature()
    {
        var (clients, _, api) = Model(); using var _ = api;
        clients.OpenDetail("kitchen-1");
        var detail = clients.Detail;
        Assert.Empty(detail.SystemFigures); // The room reported no figures yet.
        const string Metrics = """
            {"server":{},"rooms":[{"client":"other","metrics":{"cpuPercent":90}},{"client":"kitchen-1","metrics":{"cpuPercent":1.5,"systemCpuPercent":CPU,
            "memoryBytes":4640768,"systemMemoryTotalBytes":500000000,"systemMemoryAvailableBytes":400000000,"temperatureC":70,"cpuMhz":996,"cpuCores":1,
            "machineModel":"Galdrun Connector 3","cpuModel":"ARMv7","cpuArchitecture":"armv7l","uptimeMs":7527445,"threads":8,"handles":13,"networkLink":"ethernet"}}]}
            """;
        foreach (var cpu in new[] { 3.0, 5.0 })
            detail.ApplySystem(Metrics.Replace("CPU", cpu.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
        Assert.Equal(["CPU", "Memory", "Chip temperature", "Clock"], detail.SystemFigures.Select(f => f.Label));
        Assert.Equal([3.0, 5.0], detail.SystemFigures[0].Points);
        Assert.Equal(20, detail.SystemFigures[1].Points[^1], 3);
        Assert.Contains("Galdrun", detail.SystemFigures[0].Detail);
        Assert.Contains(detail.DeviceFacts, f => f.Label == "Device" && f.Value == "Galdrun Connector 3");
        Assert.Contains(detail.DeviceFacts, f => f.Label == "Galdrun running" && f.Value == "2 h 05 min");
        // The overview's row follows each second's figures in place.
        var row = detail.Sections.Single(x => x.Key == ClientDetailViewModel.Diagnostics);
        Assert.StartsWith("CPU 5 %", row.Summary, StringComparison.Ordinal);
        clients.Apply(new([], [Room()]));
        Assert.Same(row, detail.Sections.Single(x => x.Key == ClientDetailViewModel.Diagnostics));
    }

    [Fact]
    public void Sync_and_buffer_follow_the_rooms_sync_event_with_a_graph_each()
    {
        var (clients, _, api) = Model(); using var _ = api;
        clients.OpenDetail("kitchen-1");
        var detail = clients.Detail;
        Assert.Equal("1.3 ppm", detail.Figures[0].Value.Replace(",", ".", StringComparison.Ordinal)); // From the snapshot.
        Assert.Empty(detail.Figures[0].Points);
        foreach (var drift in new[] { 2.0, 2.5, 3.0 })
            detail.ApplySync("""{"rooms":[{"client":"other","sync":{"driftPpm":9}},{"client":"kitchen-1","sync":{"driftPpm":DRIFT,"offsetUs":5,"appliedPpm":1},"bufferedMs":1800,"playback":{"underruns":4},"rejoins":2}]}"""
                .Replace("DRIFT", drift.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
        Assert.Equal("3.0 ppm", detail.Figures[0].Value.Replace(",", ".", StringComparison.Ordinal));
        Assert.Equal([2.0, 2.5, 3.0], detail.Figures[0].Points);
        Assert.Equal([1800.0, 1800.0, 1800.0], detail.Figures.Single(f => f.Label == "Buffer").Points);
        Assert.Equal("4 / 2", detail.Figures.Single(f => f.Label == "Underruns / rejoins").Value);
        // Not corrected (its plan says so): the applied correction is dimmed.
        Assert.True(detail.Figures.Single(f => f.Label.StartsWith("Applied", StringComparison.Ordinal)).Off);
        // Another client starts its own graphs.
        clients.Apply(new([], [Room(), Room() with { Client = "desk", Name = "Desk", Actual = Room().Actual! with { Client = "desk" } }]));
        clients.OpenDetail("desk");
        Assert.Empty(detail.Figures[0].Points);
    }

    [Fact]
    public async Task Device_settings_are_read_when_opened_and_changed_one_by_one()
    {
        var (clients, sent, api) = Model(r =>
        {
            if (r.Method != HttpMethod.Get)
                return r.RequestUri!.AbsolutePath.Split('/')[^1] switch
                {
                    "leds" => FakeHttp.Json("{\"supported\":true,\"off\":true}"),
                    "power" => FakeHttp.Json("{\"supported\":true,\"state\":\"on\",\"deepSleep\":true,\"standbyAfterSeconds\":1800,\"deepSleepAfterSeconds\":3600}"),
                    _ => null,
                };
            return r.RequestUri!.AbsolutePath.Split('/')[^1] switch
            {
                "network" => FakeHttp.Json("{\"supported\":true,\"network\":{\"ethernet\":{\"speedMbps\":\"auto\"}}}"),
                "leds" => FakeHttp.Json("{\"supported\":true,\"off\":false}"),
                "power" => FakeHttp.Json("{\"supported\":true,\"state\":\"on\",\"deepSleep\":true,\"standbyAfterSeconds\":1200,\"deepSleepAfterSeconds\":3600}"),
                "bluetooth" => FakeHttp.Json("{\"error\":\"unsupported\",\"message\":\"no bluetooth\"}", HttpStatusCode.Conflict),
                _ => null,
            };
        });
        using var _ = api;
        clients.OpenDetail("kitchen-1");
        var detail = clients.Detail;
        detail.OpenSectionCommand.Execute(ClientDetailViewModel.Device);
        await Task.Delay(50, Ct);
        Assert.True(detail.HasEthernet); Assert.True(detail.HasLeds); Assert.True(detail.LedsOn); Assert.False(detail.HasBluetooth);
        Assert.True(detail.HasPower); Assert.True(detail.HasDeepSleep); Assert.Equal("20 min", detail.StandbyText); Assert.Equal("1 h", detail.DeepSleepText);
        Assert.Equal("auto", detail.SelectedEthernet?.Value); Assert.Empty(sent);
        detail.LedsOn = false; await Task.Delay(50, Ct);
        Assert.Equal("PATCH /api/v1/rooms/kitchen-1/leds {\"off\":true}", Assert.Single(sent));
        Assert.False(detail.LedsOn); // As the device answered.
        // The idle times: stepped sliders, both sent together.
        detail.StandbyStep += 1; await Task.Delay(50, Ct);
        Assert.Equal("30 min", detail.StandbyText);
        Assert.Equal("PATCH /api/v1/rooms/kitchen-1/power {\"standbyAfterSeconds\":1800,\"deepSleepAfterSeconds\":3600}", sent[^1]);
    }

    // Without a USB adapter plugged in the page says there is no Bluetooth instead of offering its buttons.
    [Theory]
    [InlineData("""{"adapter":false}""", false)]
    [InlineData("""{"pairing":false,"scanning":false,"quality":"high","headphones":null,"devices":[],"busy":false}""", true)]
    public async Task Bluetooth_shows_its_settings_only_with_an_adapter(string bluetooth, bool available)
    {
        var (clients, _, api) = Model(r => r.RequestUri!.AbsolutePath.EndsWith("/control", StringComparison.Ordinal)
            ? FakeHttp.Json("{\"client\":\"kitchen-1\",\"answer\":{\"bluetooth\":" + bluetooth + "}}") : null);
        using var _1 = api;
        clients.OpenDetail("kitchen-1");
        clients.Detail.OpenSectionCommand.Execute(ClientDetailViewModel.Bluetooth);
        await Task.Delay(100, Ct);
        Assert.False(clients.Detail.IsSectionLoading); Assert.Equal(available, clients.Detail.HasBluetoothHeadphones);
        clients.Detail.Section = null; // Stops its polling.
    }

    // The page follows a USB adapter pulled out and plugged in, and its search shows until the client is done.
    [Fact]
    public async Task Bluetooth_follows_its_adapter_and_shows_its_search()
    {
        const string idle = """{"pairing":false,"scanning":false,"quality":"high","headphones":null,"devices":[{"address":"AA","name":"Buds"}],"busy":false}""";
        var bluetooth = """{"adapter":false}"""; var refuse = false;
        var (clients, sent, api) = Model(r => !r.RequestUri!.AbsolutePath.EndsWith("/control", StringComparison.Ordinal)
            ? r.RequestUri.AbsolutePath.EndsWith("/bluetooth", StringComparison.Ordinal) ? FakeHttp.Json("""{"quality":"high","busy":false}""") : null
            : refuse ? FakeHttp.Json("""{"error":"unavailable","message":"busy"}""", HttpStatusCode.ServiceUnavailable)
            : FakeHttp.Json("{\"client\":\"kitchen-1\",\"answer\":{\"bluetooth\":" + bluetooth + "}}"));
        using var _1 = api;
        clients.OpenDetail("kitchen-1");
        var detail = clients.Detail;
        detail.OpenSectionCommand.Execute(ClientDetailViewModel.Bluetooth);
        await Task.Delay(100, Ct);
        Assert.False(detail.HasBluetoothHeadphones);
        bluetooth = idle; await detail.PollBluetoothAsync();
        Assert.True(detail.HasBluetoothHeadphones); Assert.True(detail.HasBluetooth); Assert.False(detail.IsBluetoothScanning);
        var devices = detail.BluetoothDevices;
        await detail.PollBluetoothAsync(); Assert.Same(devices, detail.BluetoothDevices);
        refuse = true; await detail.PollBluetoothAsync(); Assert.True(detail.HasBluetoothHeadphones); // Kept.
        refuse = false;

        bluetooth = """{"pairing":false,"scanning":true,"quality":"high","headphones":null,"devices":[],"busy":true}""";
        await detail.ScanBluetoothCommand.ExecuteAsync(null); Assert.True(detail.IsBluetoothScanning);
        bluetooth = idle; await detail.PollBluetoothAsync();
        Assert.False(detail.IsBluetoothScanning); Assert.Single(detail.BluetoothDevices);

        // An open pairing counts down and can be closed, but only on a client that says how long it is open.
        bluetooth = """{"pairing":true,"scanning":false,"devices":[],"busy":false}"""; await detail.PollBluetoothAsync();
        Assert.False(detail.CanClosePairing); Assert.Equal("Pairing is open: a phone can connect now", detail.BluetoothState);
        bluetooth = """{"pairing":true,"pairingSeconds":95,"scanning":false,"devices":[],"busy":false}"""; await detail.PollBluetoothAsync();
        Assert.True(detail.CanClosePairing); Assert.Equal("Pairing is open for 1:35: a phone can connect now", detail.BluetoothState);
        bluetooth = idle; await detail.ClosePairingCommand.ExecuteAsync(null);
        Assert.Equal("POST /api/v1/rooms/kitchen-1/control {\"command\":\"pairBluetooth\",\"params\":{\"open\":false}}", sent[^1]);
        Assert.False(detail.CanClosePairing); Assert.Equal("Pairing is closed", detail.BluetoothState);

        bluetooth = """{"adapter":false}"""; await detail.PollBluetoothAsync();
        Assert.False(detail.HasBluetoothHeadphones);
        detail.Section = null; // Stops its polling.
    }

    // The settings only the client's own web page had, relayed by the server and the core (POST rooms/{client}/control).
    [Fact]
    public async Task The_clients_own_settings_are_read_and_sent_through_the_relay()
    {
        var (clients, sent, api) = Model(r =>
        {
            if (!r.RequestUri!.AbsolutePath.EndsWith("/control", StringComparison.Ordinal)) return null;
            var command = System.Text.Json.JsonDocument.Parse(r.Content!.ReadAsStringAsync().Result).RootElement.GetProperty("command").GetString();
            return FakeHttp.Json("{\"client\":\"kitchen-1\",\"answer\":" + (command switch
            {
                "getCpu" or "setCpu" => """{"supported":true,"cpu":{"mhz":792,"configured":true,"defaultMhz":792,"currentMhz":792,"governor":"performance","frequenciesMhz":[792,996]}}""",
                "getSsh" => """{"supported":true,"ssh":{"user":"root","enabled":false,"passwordSet":false,"running":false}}""",
                "getActive" => """{"active":true}""",
                "getNetwork" or "setNetwork" => """{"supported":true,"network":{"device":{"name":"","defaultName":"connector3"},"ethernet":{"speedMbps":"auto","ipMode":"dhcp","currentIp":"10.0.0.74"},"wifi":{"ssid":"Home","bssid":"aa:bb","radio":"","country":"AT","ipMode":"dhcp","passwordSet":true,"radios":[{"id":"50:1e","interface":"mlan0"}]}}}""",
                "getDac" or "setDac" => """{"supported":true,"dac":{"codec":"PCM5122","card":"Card","controls":[{"name":"Digital Playback Volume","type":"integer","min":0,"max":255,"step":1,"values":[200,200]},{"name":"Output Switch","type":"boolean","min":0,"max":1,"step":1,"values":[1],"readOnly":true}]},"roomVolume":false}""",
                "getAudioProfile" => """{"supported":false}""",
                _ => "{}",
            }) + "}");
        });
        using var _ = api;
        clients.OpenDetail("kitchen-1");
        var detail = clients.Detail;
        detail.OpenSectionCommand.Execute(ClientDetailViewModel.Device);
        await Task.Delay(100, Ct);
        Assert.Equal(["792", "996"], detail.CpuSpeeds.Select(o => o.Value)); Assert.Equal("792", detail.CpuSpeed?.Value);
        Assert.True(detail.HasSsh); Assert.False(detail.SshOn); Assert.Empty(sent);
        detail.CpuSpeed = detail.CpuSpeeds[1];
        await Task.Delay(50, Ct);
        Assert.Equal("POST /api/v1/rooms/kitchen-1/control {\"command\":\"setCpu\",\"params\":{\"mhz\":996}}", sent[^1]);
        // Switching SSH on the first time asks for a new password in a popup; the two must match; cancel switches back.
        sent.Clear();
        detail.SshOn = true;
        Assert.True(detail.SshDialog); Assert.True(detail.SshAsksNew); Assert.Empty(sent);
        detail.SshPassword = "a"; detail.SshRepeat = "b";
        await Assert.ThrowsAsync<ArgumentException>(() => detail.SaveSshCommand.ExecuteAsync(null));
        detail.CancelSshCommand.Execute(null);
        Assert.False(detail.SshDialog); Assert.False(detail.SshOn); Assert.Empty(sent);

        detail.OpenSectionCommand.Execute(ClientDetailViewModel.Network);
        await Task.Delay(100, Ct);
        Assert.True(detail.HasNetwork); Assert.Equal("Home", detail.WifiSsid); Assert.Equal("Empty: connector3", detail.DeviceNameHint);
        detail.WifiSsid = "Garden"; detail.WifiPassword = "secret"; detail.DeviceName = "Kitchen box";
        sent.Clear();
        await detail.SaveNetworkCommand.ExecuteAsync(null); Assert.Empty(sent); // Asks first: the client reconnects.
        await detail.SaveNetworkCommand.ExecuteAsync(null);
        var network = System.Text.Json.JsonDocument.Parse(sent[^1][sent[^1].IndexOf('{')..]).RootElement;
        Assert.Equal("setNetwork", network.GetProperty("command").GetString());
        var p = network.GetProperty("params");
        Assert.Equal("Kitchen box", p.GetProperty("device").GetProperty("name").GetString());
        Assert.Equal("Garden", p.GetProperty("wifi").GetProperty("ssid").GetString());
        Assert.Equal("", p.GetProperty("wifi").GetProperty("bssid").GetString()); // Another network: any access point.
        Assert.Equal("secret", p.GetProperty("wifi").GetProperty("password").GetString());
        Assert.Equal("auto", p.GetProperty("ethernet").GetProperty("speedMbps").GetString());
        Assert.Equal("", detail.WifiPassword);

        detail.OpenSectionCommand.Execute(ClientDetailViewModel.Audio);
        await Task.Delay(100, Ct);
        Assert.Equal("PCM5122", detail.DacName);
        // The hardware output level and switch are the room's volume and mute: not listed.
        Assert.Equal(["Digital Playback Volume — left", "Digital Playback Volume — right"], detail.DacControls.Select(c => c.Label));
        sent.Clear();
        detail.DacControls[1].Value = 180;
        await Task.Delay(50, Ct);
        Assert.Equal("POST /api/v1/rooms/kitchen-1/control {\"command\":\"setDac\",\"params\":{\"card\":\"Card\",\"controls\":{\"Digital Playback Volume\":[200,180]}}}", Assert.Single(sent));
    }

    // Hidden, the client page leaves the snapshots alone (each rebuilds much of it); shown again, it catches up.
    [Fact]
    public void The_client_page_follows_snapshots_only_while_shown()
    {
        var (clients, _, api) = Model();
        using var _ = api;
        clients.OpenDetail("kitchen-1");
        var detail = clients.Detail;
        var inputs = JsonDocument.Parse("""[{"id":"Preset 1","kind":"button","bindings":{"click":{"action":"action1"}}}]""").RootElement;
        clients.DetailShown = false;
        clients.Apply(new([], [Room() with { Actual = Room().Actual! with { Inputs = inputs } }]));
        Assert.DoesNotContain(detail.Sections, s => s.Key == ClientDetailViewModel.Buttons);
        clients.DetailShown = true;
        Assert.Contains(detail.Sections, s => s.Key == ClientDetailViewModel.Buttons);
    }

    // Buttons & encoders only for a client that has any; a gesture changed goes on its own, with a volume action's
    // step and scope; deep sleep is offered only where the client has it.
    [Fact]
    public void Buttons_and_encoders_show_for_a_client_that_has_them_and_a_gesture_goes_on_its_own()
    {
        var (clients, sent, api) = Model();
        using var _ = api;
        clients.OpenDetail("kitchen-1");
        var detail = clients.Detail;
        Assert.DoesNotContain(detail.Sections, s => s.Key == ClientDetailViewModel.Buttons);

        var inputs = JsonDocument.Parse("""[{"id":"Preset 1","kind":"button","bindings":{"click":{"action":"action1"},"longPress":{"action":"none"}}},{"id":"Volume","kind":"encoder","bindings":{"clockwise":{"action":"volumeUp","step":0.03,"scope":"zone"}}}]""").RootElement;
        var room = Room() with { Actual = Room().Actual! with { Inputs = inputs, DeepSleep = false } };
        clients.Apply(new([], [room]));
        Assert.Contains(detail.Sections, s => s.Key == ClientDetailViewModel.Buttons);
        Assert.Equal(["Preset 1", "Volume"], detail.Inputs.Select(i => i.Id));
        var turn = detail.Inputs[1].Gestures[0];
        Assert.Equal(("Turn right", "volumeUp", 3.0, "zone"), (turn.Label, turn.Action.Value, turn.Amount, turn.Scope.Value));
        Assert.DoesNotContain(detail.Inputs[0].Gestures[0].Actions, a => a.Value == "deepSleep");

        sent.Clear();
        var click = detail.Inputs[0].Gestures[0];
        click.Action = click.Actions.Single(a => a.Value == "togglePause");
        Assert.Equal("PATCH /api/v1/rooms/kitchen-1/inputs/Preset%201 {\"click\":{\"action\":\"togglePause\"}}", Assert.Single(sent));
    }

    [Fact]
    public async Task An_away_room_is_forgotten_after_a_second_tap_and_the_page_closes()
    {
        var (clients, sent, api) = Model(r => r.Method == HttpMethod.Delete ? new HttpResponseMessage(HttpStatusCode.NoContent) : null);
        using var _ = api;
        clients.Apply(new([], [Room(connected: false)]));
        clients.OpenDetail("kitchen-1");
        var detail = clients.Detail; var closed = 0; detail.Closed += () => closed++;
        Assert.True(detail.CanForget); Assert.True(detail.HasOfflineNote);
        await detail.ForgetCommand.ExecuteAsync(null);
        Assert.Empty(sent); Assert.Equal("Sure?", detail.ForgetLabel);
        await detail.ForgetCommand.ExecuteAsync(null);
        Assert.Equal("DELETE /api/v1/rooms/kitchen-1", Assert.Single(sent)); Assert.Equal(1, closed);
    }

    [AvaloniaFact]
    public void The_page_opens_from_the_list_and_back_closes_a_section_first()
    {
        var view = new MainView(loadPreferences: false);
        var window = new Window { Width = 390, Height = 844, Content = view };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            var model = (ShellViewModel)view.DataContext!;
            model.SelectedPage = "Clients";
            model.Clients.Apply(new([], [Room()])); Dispatcher.UIThread.RunJobs();
            model.Clients.Clients[0].OpenCommand.Execute(null); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Equal("Client", model.SelectedPage); Assert.Equal("Kitchen", model.Heading);
            var page = view.GetVisualDescendants().OfType<ClientDetailView>().Single();
            Assert.True(page.IsEffectivelyVisible);
            Assert.Equal(10, page.FindControl<ItemsControl>("SectionList")!.ItemCount);
            model.Clients.Detail.OpenSectionCommand.Execute(ClientDetailViewModel.Diagnostics); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Equal("Diagnostics", model.Heading); Assert.True(page.FindControl<ItemsControl>("PlaybackFactList")!.IsEffectivelyVisible);
            Assert.True(model.GoBack()); Assert.Equal("Client", model.SelectedPage); Assert.True(model.Clients.Detail.IsOverview); Assert.Equal("Kitchen", model.Heading);
            Assert.True(model.GoBack()); Assert.Equal("Clients", model.SelectedPage);
        }
        finally { window.Close(); }
    }
}
