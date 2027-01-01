using System.Net;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Multiroom.App.Api;

namespace Multiroom.App.Tests;

// The Settings and Providers pages: what they read, what each setting sends, and that showing them sends nothing.
public sealed class SettingsPagesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Dictionary<string, string> Server = new()
    {
        ["settings/playback"] = """{"groupBooks":true,"resumeBooks":false,"findRadioLikes":true,"sleepFadeSeconds":30}""",
        ["settings/logging"] = """{"level":"warn","saved":true,"levels":["error","warn","info","debug","trace"]}""",
        ["cores"] = """{"configured":"127.0.0.1:4713","connected":"127.0.0.1:4713","cores":[{"coreId":"core-a","host":"127.0.0.1","controlPort":4713,"version":"0.1.0"},{"coreId":"core-b","host":"10.0.0.9","controlPort":4713,"version":"0.1.0"}]}""",
        ["core/audio"] = """{"audio":{"startDelayMs":500,"memoryLimitMb":64,"resampler":"soxr","maxSampleRate":192000},"live":["startDelayMs","memoryLimitMb"],"memoryLimit":{"mb":64,"minMb":8,"usedMb":3,"maxMb":24530},"resamplers":["r8brain","soxr"]}""",
        ["library/folders"] = """[{"id":"1","type":"smb","path":"smb://nas/media/music","enabled":true,"origin":"api","state":"ready","lastPass":"2026-12-06T17:28:07Z","lastPassResult":{"files":48911,"unreadable":43}},{"id":"2","type":"local","path":"/music","enabled":true,"origin":"config","state":"ready"}]""",
        ["providers"] = """[{"id":"local","state":"ready"},{"id":"tidal","state":"authRequired","detail":"sign in; device code"},{"id":"qobuz","state":"ready"}]""",
        ["artwork"] = """{"musicBrainz":{"enabled":true},"fanartTv":{"enabled":false,"hasKey":true},"progress":{"enriched":5,"failed":0,"pending":1},"store":{"images":3,"bytes":3145728,"notFound":0}}""",
        ["ai/settings"] = """{"defaultProvider":"openai","defaultModel":"gpt","disabledProviders":["groq"],"agent":{"maxToolCalls":40,"timeoutSeconds":120,"tokenBudget":200000,"maxConcurrent":2},"reasoning":{"agent":"low","suggestions":"default"},"webLookup":"whenAvailable","proposals":{"enabled":true,"intervalHours":24,"keep":200}}""",
        ["ai/providers"] = """[{"id":"openai","displayName":"OpenAI","authMethods":["apiKey","oauth"],"enabled":true,"configured":true,"hasKey":false,"origin":"api","hasToken":true},{"id":"groq","displayName":"Groq","authMethods":["apiKey"],"enabled":false,"configured":false,"detail":"no API key","hasKey":false,"origin":"none"}]""",
        ["status"] = """{"version":"1","core":{"connected":true,"connections":1,"zones":1,"rooms":1,"queuedEvents":0,"droppedEvents":0},"library":{"indexer":{"queueDepth":0,"scanned":10,"indexed":9,"failed":1}},"providers":[],"events":{"subscribers":1,"held":0,"dropped":0}}""",
    };

    private static (MultiroomClient Api, List<string> Sent) Fake()
    {
        var sent = new List<string>();
        var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (r, ct) =>
        {
            var path = r.RequestUri!.AbsolutePath["/api/v1/".Length..];
            if (r.Method == HttpMethod.Get)
                return Server.TryGetValue(path, out var json) ? FakeHttp.Json(json) : FakeHttp.Json("""{"error":"notFound","message":"no"}""", HttpStatusCode.NotFound);
            sent.Add($"{r.Method} {path} {(r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct))}".Trim());
            return r.Method == HttpMethod.Delete ? new HttpResponseMessage(HttpStatusCode.NoContent) : FakeHttp.Json("{}");
        }));
        return (api, sent);
    }

    // Requests run one at a time (the shell's lock): Settings reads the AI's defaults and proposals within its own
    // request. Starting a second one from inside it waited for itself, and the page never finished loading.
    [AvaloniaFact]
    public async Task Settings_read_the_ais_sections_within_their_own_request()
    {
        var (api, _) = Fake(); using var __ = api;
        var shell = new ShellViewModel(preferencesPath: Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var gate = new SemaphoreSlim(1);
        async Task OneAtATime(Func<MultiroomClient, CancellationToken, Task> request)
        {
            await gate.WaitAsync(Ct);
            try { await request(api, Ct); } finally { gate.Release(); }
        }
        var settings = new SettingsViewModel(OneAtATime, shell);
        await settings.LoadAsync().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal("OpenAI · gpt", settings.Sections.Single(s => s.Key == SettingsViewModel.AiDefaults).Summary);
        Assert.Equal("Every 24 h", settings.Sections.Single(s => s.Key == SettingsViewModel.Proposals).Summary);
    }

    [AvaloniaFact]
    public async Task Settings_read_the_server_and_send_one_setting_at_a_time()
    {
        var (api, sent) = Fake(); using var _ = api;
        var shell = new ShellViewModel(preferencesPath: Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var settings = new SettingsViewModel(a => a(api, Ct), shell) { SendDelay = TimeSpan.Zero };
        await settings.LoadAsync();
        Assert.Empty(sent); // Reading sends nothing.
        Assert.True(settings.GroupBooks); Assert.Equal(30, settings.SleepFade.Value);
        Assert.Equal(["core-a", "core-b"], settings.Cores.Select(c => c.Id)); Assert.True(settings.Cores[0].Connected);
        Assert.Equal(["startDelayMs", "memoryLimitMb"], settings.Timings.Select(t => t.Key));
        Assert.Contains(settings.AudioFixed, f => f.Label == "maxSampleRate");
        Assert.Equal("soxr", settings.SelectedResampler?.Value); Assert.Equal("warn", settings.SelectedLogLevel?.Value);
        Assert.Equal("Start delay 500 ms · memory 64 MB", settings.Sections.Single(s => s.Key == SettingsViewModel.CoreAudio).Summary);

        settings.GroupBooks = false;
        settings.SleepFade.UpCommand.Execute(null);
        settings.Timings[0].DownCommand.Execute(null);
        Assert.False(settings.ResamplerLacksDrift);
        settings.SelectedResampler = settings.Resamplers[0];
        Assert.True(settings.ResamplerLacksDrift); // r8brain: the page warns.
        settings.SelectedLogLevel = settings.LogLevels[2];
        await settings.UseCoreCommand.ExecuteAsync(settings.Cores[1]); // Asks first.
        Assert.Equal("Sure?", settings.Cores[1].UseLabel);
        await settings.UseCoreCommand.ExecuteAsync(settings.Cores[1]);
        Assert.Equal([
            "PATCH settings/playback {\"groupBooks\":false}",
            "PATCH settings/playback {\"sleepFadeSeconds\":35}",
            "PATCH core/audio {\"startDelayMs\":490}",
            "PUT core/resampler {\"resampler\":\"r8brain\"}",
            "PUT settings/logging {\"level\":\"info\"}",
            "PUT core/selection {\"coreId\":\"core-b\"}",
        ], sent);
    }

    // The core audio keys used after a restart: offered as choices and sliders, each sent on its own, the pending
    // ones named, and the restart asked once more first.
    [AvaloniaFact]
    public async Task Core_audio_sends_the_settings_used_after_a_restart()
    {
        var sent = new List<string>();
        var restarted = false;
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (r, ct) =>
        {
            var path = r.RequestUri!.AbsolutePath["/api/v1/".Length..];
            if (r.Method == HttpMethod.Get)
                return path == "core/audio"
                    ? FakeHttp.Json("""{"audio":{"startDelayMs":500,"resampler":"soxr","maxSampleRate":192000,"packetDurationMs":20,"correctionLimitPpm":100,"dither":"off","audioControl":"auto"},"live":["startDelayMs"],"restart":["maxSampleRate","correctionLimitPpm","audioControl","dither"],"restartPending":""" + (restarted ? "[]" : """["dither"]""") + ""","memoryLimit":{"mb":64,"minMb":8,"usedMb":3}}""")
                    : FakeHttp.Json("""{"error":"notFound","message":"no"}""", HttpStatusCode.NotFound);
            sent.Add($"{r.Method} {path} {(r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct))}".Trim());
            restarted |= path == "core/restart";
            return FakeHttp.Json("{}");
        }));
        var shell = new ShellViewModel(preferencesPath: Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var settings = new SettingsViewModel(a => a(api, Ct), shell) { SendDelay = TimeSpan.Zero };
        await settings.LoadAsync();
        Assert.Empty(sent);
        Assert.Equal(["correctionLimitPpm"], settings.RestartValues.Select(v => v.Key));
        Assert.Equal("192000", settings.SelectedSampleRate?.Value);
        Assert.Equal("auto", settings.SelectedHouseAudioControl?.Value);
        Assert.Equal("off", settings.SelectedDither?.Value);
        Assert.Contains("dither", settings.RestartNote);
        Assert.Equal(["packetDurationMs"], settings.AudioFixed.Select(f => f.Label));

        settings.RestartValues[0].UpCommand.Execute(null);
        settings.SelectedSampleRate = settings.SampleRates.Single(o => o.Value == "96000");
        settings.SelectedDither = settings.Dithers.Single(o => o.Value == "tpdf");
        await settings.RestartCoreCommand.ExecuteAsync(null); // Asks first.
        Assert.StartsWith("Sure?", settings.RestartLabel);
        await settings.RestartCoreCommand.ExecuteAsync(null);
        Assert.Equal([
            "PATCH core/audio {\"correctionLimitPpm\":110}",
            "PATCH core/audio {\"maxSampleRate\":96000}",
            "PATCH core/audio {\"dither\":\"tpdf\"}",
            "POST core/restart",
        ], sent);
        // The note goes once the restarted core answers with nothing pending.
        Assert.Contains("restarting", settings.RestartNote);
        for (var i = 0; i < 50 && settings.RestartNote != ""; i++) await Task.Delay(100, Ct);
        Assert.Equal("", settings.RestartNote);
    }

    // Qobuz's sign-in: the pasted address goes to the server once and is cleared; a refusal shows the server's words.
    [Fact]
    public async Task Qobuz_completes_with_the_pasted_address_and_shows_why_it_was_refused()
    {
        var sent = new List<string>();
        var refuse = true;
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp(async (r, ct) =>
        {
            sent.Add($"{r.Method} {r.RequestUri!.AbsolutePath} {(r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct))}".Trim());
            return refuse
                ? FakeHttp.Json("""{"error":"invalidArgument","message":"Qobuz refused the sign-in code"}""", HttpStatusCode.BadRequest)
                : FakeHttp.Json("""{"state":"ready","detail":"user 1"}""");
        }));
        var providers = new ProvidersViewModel(a => a(api, Ct)) { SendDelay = TimeSpan.Zero };
        providers.QobuzCode = " https://play.qobuz.com/discover?code_autorisation=c1 ";
        await providers.QobuzCompleteCommand.ExecuteAsync(null);
        Assert.Equal("""POST /api/v1/providers/qobuz/login/complete {"code":"https://play.qobuz.com/discover?code_autorisation=c1"}""", sent.Single());
        Assert.Equal("", providers.QobuzCode);
        Assert.Equal("Qobuz refused the sign-in code", providers.QobuzNote);

        refuse = false; providers.QobuzCode = "c2";
        await providers.QobuzCompleteCommand.ExecuteAsync(null);
        Assert.Equal(("Ready", ""), (providers.QobuzState, providers.QobuzNote));
    }

    // A music service not activated on the server is not offered, and its page closes when it is deactivated.
    [Fact]
    public async Task Providers_offer_only_the_music_services_the_server_lists()
    {
        var list = """[{"id":"local","state":"ready"}]""";
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) => Task.FromResult(r.RequestUri!.AbsolutePath == "/api/v1/providers"
            ? FakeHttp.Json(list) : FakeHttp.Json("""{"error":"notFound","message":"no"}""", HttpStatusCode.NotFound))));
        var providers = new ProvidersViewModel(a => a(api, Ct)) { SendDelay = TimeSpan.Zero };
        string[] Keys() => [.. providers.Sections.Select(s => s.Key)];
        string[] without = [ProvidersViewModel.Library, ProvidersViewModel.Artwork, ProvidersViewModel.AiProviders];
        Assert.Equal(without, Keys());
        await providers.LoadAsync();
        Assert.Equal(without, Keys());

        list = """[{"id":"local","state":"ready"},{"id":"tidal","state":"authRequired"}]""";
        await providers.LoadAsync();
        Assert.Equal([ProvidersViewModel.Library, ProvidersViewModel.Tidal, ProvidersViewModel.Artwork, ProvidersViewModel.AiProviders], Keys());
        providers.OpenSectionCommand.Execute(ProvidersViewModel.Tidal);

        list = """[{"id":"local","state":"ready"}]""";
        await providers.LoadAsync();
        Assert.Equal(without, Keys()); Assert.Null(providers.Section);
    }

    [Fact]
    public async Task Providers_read_the_server_and_send_one_setting_at_a_time()
    {
        var (api, sent) = Fake(); using var _ = api;
        var providers = new ProvidersViewModel(a => a(api, Ct)) { SendDelay = TimeSpan.Zero };
        await providers.LoadAsync();
        Assert.Empty(sent);
        Assert.Equal(2, providers.Folders.Count); Assert.Contains("48911 files", providers.Folders[0].Detail);
        Assert.False(providers.Folders[1].Editable); // From the config file.
        Assert.Equal("Sign-in needed: sign in", providers.TidalState); Assert.Equal("Ready", providers.QobuzState);
        Assert.True(providers.MusicBrainz); Assert.True(providers.FanartHasKey);
        Assert.Equal("openai", providers.DefaultProvider?.Id); Assert.Equal("low", providers.ReasoningAgent?.Value);
        Assert.Equal(24, providers.Interval.Value); Assert.Equal(40, providers.ToolCalls.Value);
        Assert.False(providers.AiProviderItems[1].Enabled);
        Assert.Contains("1 failed", providers.IndexerNote);

        providers.Folders[0].Enabled = false;
        providers.Folders[0].HoldsSelected = FolderItem.Holds[2];
        providers.Folders[0].RemoveCommand.Execute(null); Assert.Equal("Sure?", providers.Folders[0].RemoveLabel);
        providers.FanartTv = true;
        providers.WebLookup = ProvidersViewModel.WebLookups[0];
        providers.AiProviderItems[1].Key = "secret"; providers.AiProviderItems[1].SetKeyCommand.Execute(null);
        providers.AiProviderItems[1].Enabled = true;
        providers.Interval.UpCommand.Execute(null);
        await Task.Delay(100, Ct);
        Assert.Equal("PATCH library/folders/1 {\"enabled\":false}", sent[0]);
        Assert.Equal("PATCH library/folders/1 {\"mediaType\":\"audiobook\"}", sent[1]);
        Assert.Contains("PATCH artwork {\"fanartTv\":true}", sent);
        Assert.Contains("PATCH ai/settings {\"webLookup\":\"off\"}", sent);
        Assert.Contains("PUT ai/providers/groq/key {\"key\":\"secret\"}", sent);
        Assert.Contains("PATCH ai/settings {\"disabledProviders\":[]}", sent);
        Assert.Contains(sent, s => s.StartsWith("PATCH ai/settings {\"proposals\":{\"enabled\":true,", StringComparison.Ordinal) && s.Contains("\"intervalHours\":25") && s.Contains("\"keep\":200"));
        Assert.DoesNotContain(sent, s => s.StartsWith("DELETE", StringComparison.Ordinal)); // The folder's remove asked first.
    }

    // A slider clamps a value outside its range as soon as it is bound; that must not count as a change. It sent the
    // defaults of the proposals and agent settings over the server's when the page was only built.
    [AvaloniaFact]
    public void Showing_the_pages_sends_nothing()
    {
        var sent = 0;
        var providers = new ProvidersViewModel(_ => { sent++; return Task.CompletedTask; }) { SendDelay = TimeSpan.Zero };
        var window = new Window { Width = 390, Height = 844, Content = new ProvidersView { DataContext = providers } };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            foreach (var section in providers.Sections) { providers.OpenSectionCommand.Execute(section.Key); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            Assert.Equal(0, sent);
            Assert.Equal(1, providers.Interval.Value); // Its minimum until the server's value is in.
        }
        finally { window.Close(); }
    }
}
