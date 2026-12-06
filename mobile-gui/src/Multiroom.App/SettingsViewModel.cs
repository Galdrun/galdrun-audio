using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// A core this server can use (GET cores): the one connected is lit; Use asks once more before it switches.
public sealed partial class CoreChoice(string id, string address, string version, bool connected) : ObservableObject
{
    public string Id { get; } = id;
    public string Address { get; } = address;
    public string Version { get; } = version;
    public bool Connected { get; } = connected;
    [ObservableProperty] private bool _confirm;
    public string UseLabel => Confirm ? "Sure?" : "Use";
    partial void OnConfirmChanged(bool value) => OnPropertyChanged(nameof(UseLabel));
}

// The Settings page, as the web interface's (server-gui Settings) and in the style of a client's page: this app's own
// settings, then the server's: the core it uses, playback, the core's audio timings, its resampler and logging.
public sealed partial class SettingsViewModel : SectionedViewModel
{
    public const string App = "App", Core = "Server core", Playback = "Playback", CoreAudio = "Core audio", Resampler = "Resampler", Logging = "Logging";
    public override string Title => "Settings";
    // This app's settings live in the shell (kept with the preferences).
    public ShellViewModel Shell { get; }

    public SettingsViewModel(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute, ShellViewModel shell) : base(execute)
    {
        Shell = shell;
        Sections =
        [
            new(App, "App", "M 7,2 L 17,2 L 17,22 L 7,22 Z M 11,19 L 13,19"),
            new(Core, "Server core", "M 7,7 L 17,7 L 17,17 L 7,17 Z M 10,3 L 10,7 M 14,3 L 14,7 M 10,17 L 10,21 M 14,17 L 14,21 M 3,10 L 7,10 M 3,14 L 7,14 M 17,10 L 21,10 M 17,14 L 21,14"),
            new(Playback, "Playback", "M 8,5 L 19,12 L 8,19 Z"),
            new(CoreAudio, "Core audio", "M 3,12 L 6,12 L 8,6 L 11,18 L 14,4 L 17,16 L 19,12 L 21,12"),
            new(Resampler, "Resampler", "M 12,21 a 9,9 0 1,1 0.01,0 M 12,12 L 17,7"),
            new(Logging, "Logging", "M 5,4 L 19,4 L 19,20 L 5,20 Z M 8,8 L 16,8 M 8,12 L 16,12 M 8,16 L 13,16"),
        ];
        SleepFade = new("Sleep fade", 0, 600, 5, "s", v => SendSoon("sleepFade", () => Patch("settings/playback", new { sleepFadeSeconds = (int)v.Value })),
            "When a sleep timer runs out, the zone fades out over this time and then stops (0: at once).");
        shell.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(ShellViewModel.PlayNowKeepsQueue) or nameof(ShellViewModel.ShowPerformance)) UpdateSummaries(); };
        UpdateSummaries();
    }

    private Task Patch(string path, object body, HttpMethod? method = null) =>
        Execute(async (api, ct) => await api.SendJsonAsync(method ?? HttpMethod.Patch, path, body, ct));

    // Every part read on its own: an older server or a core away answers some and refuses others.
    protected override Task ReadAsync() => Execute(async (api, ct) =>
    {
        async Task<JsonElement?> Read(string path)
        {
            try { return (await api.JsonAsync(path, ct)).Clone(); }
            catch (ApiException) { return null; }
        }
        var playback = await Read("settings/playback");
        var cores = await Read("cores");
        var audio = await Read("core/audio");
        var logging = await Read("settings/logging");
        ApplyPlayback(playback); ApplyCores(cores); ApplyAudio(audio); ApplyLogging(logging);
        UpdateSummaries();
    });

    // --- Playback -----------------------------------------------------------------------------------------------
    private bool _loading;
    [ObservableProperty] private bool _hasPlayback;
    [ObservableProperty] private bool _groupBooks;
    [ObservableProperty] private bool _resumeBooks;
    [ObservableProperty] private bool _findRadioLikes;
    public StepValue SleepFade { get; }
    private void ApplyPlayback(JsonElement? p)
    {
        HasPlayback = p is not null;
        _loading = true;
        GroupBooks = ClientRow.Flag(p, "groupBooks") == true;
        ResumeBooks = ClientRow.Flag(p, "resumeBooks") == true;
        FindRadioLikes = ClientRow.Flag(p, "findRadioLikes") == true;
        if (!Pending("sleepFade")) SleepFade.Load(ClientRow.Number(p, "sleepFadeSeconds") ?? 0);
        _loading = false;
    }
    partial void OnGroupBooksChanged(bool value) { if (!_loading) _ = Patch("settings/playback", new { groupBooks = value }); }
    partial void OnResumeBooksChanged(bool value) { if (!_loading) _ = Patch("settings/playback", new { resumeBooks = value }); }
    partial void OnFindRadioLikesChanged(bool value) { if (!_loading) _ = Patch("settings/playback", new { findRadioLikes = value }); }

    // --- Server core --------------------------------------------------------------------------------------------
    [ObservableProperty] private IReadOnlyList<CoreChoice> _cores = [];
    [ObservableProperty] private string _coreNote = "";
    private void ApplyCores(JsonElement? c)
    {
        var connected = ClientRow.Text(c, "connected");
        Cores = ClientRow.Property(c, "cores") is { ValueKind: JsonValueKind.Array } list
            ? [.. list.EnumerateArray().Select(x =>
            {
                var address = $"{ClientRow.Text(x, "host")}:{ClientRow.Number(x, "controlPort"):0}";
                return new CoreChoice(ClientRow.Text(x, "coreId") ?? address, address, ClientRow.Text(x, "version") ?? "", address == connected);
            })]
            : [];
        CoreNote = c is null ? "The server did not answer." : $"Configured {ClientRow.Text(c, "configured") ?? "—"} · connected {connected ?? "none"}";
    }
    // Every room's playback moves to the core picked; asked once more first, as in the web interface.
    [RelayCommand] private Task UseCoreAsync(CoreChoice core)
    {
        if (!core.Confirm) { foreach (var other in Cores) other.Confirm = other == core; return Task.CompletedTask; }
        core.Confirm = false;
        return Execute(async (api, ct) => { await api.SendJsonAsync(HttpMethod.Put, "core/selection", new { coreId = core.Id }, ct); ApplyCores((await api.JsonAsync("cores", ct)).Clone()); });
    }
    [RelayCommand] private Task UseConfiguredCoreAsync() => Execute(async (api, ct) =>
    {
        await api.SendJsonAsync(HttpMethod.Put, "core/selection", new { coreId = (string?)null }, ct);
        ApplyCores((await api.JsonAsync("cores", ct)).Clone());
    });

    // --- Core audio: the timings the running core takes (live), each a slider; the rest as the core read them -----
    public ObservableCollection<StepValue> Timings { get; } = [];
    [ObservableProperty] private IReadOnlyList<ClientFact> _audioFixed = [];
    [ObservableProperty] private string _audioNote = "";
    private static readonly Dictionary<string, (string Label, double Min, double Max, double Step, string Hint)> TimingRanges = new()
    {
        ["startDelayMs"] = ("Start delay", 20, 3000, 10, "How far ahead a start or stop is placed, so every room acts on the same sample."),
        ["pauseDelayMs"] = ("Pause delay", 10, 2000, 10, "How far ahead a pause is placed: how long until it is heard."),
        ["minimumStartBufferMs"] = ("Minimum start buffer", 20, 5000, 10, "What every room must hold before a start (up to the target buffer)."),
        ["clientReadyTimeoutMs"] = ("Client ready timeout", 100, 60000, 100, "How long the first start waits for a room whose device is still opening."),
        ["seekFlushLeadMs"] = ("Seek flush lead", 10, 5000, 10, "How far past what is audible a seek cuts."),
        ["seekFillLeadMs"] = ("Seek fill lead", 0, 5000, 10, "How long after the cut the seeked audio is heard."),
        ["memoryLimitMb"] = ("Memory limit", 8, 4096, 8, "The ceiling over every zone's audio memory."),
    };
    private void ApplyAudio(JsonElement? r)
    {
        var audio = ClientRow.Property(r, "audio");
        AudioNote = r is null ? "The core is not connected: its audio settings show once it is." : "";
        var live = ClientRow.Property(r, "live") is { ValueKind: JsonValueKind.Array } l ? l.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToArray() : [];
        if (Timings.Count == 0 || !Timings.Select(t => t.Key).SequenceEqual(live))
        {
            Timings.Clear();
            foreach (var key in live)
            {
                var (label, min, max, step, hint) = TimingRanges.TryGetValue(key, out var range) ? range : (key, 0, 10000, 1, "");
                if (key == "memoryLimitMb" && ClientRow.Property(r, "memoryLimit") is { } limit)
                {
                    min = ClientRow.Number(limit, "minMb") ?? min;
                    max = Math.Min(ClientRow.Number(limit, "maxMb") ?? max, 4096);
                    hint += $" {ClientRow.Number(limit, "usedMb"):0} MB in use.";
                }
                Timings.Add(new StepValue(label, min, max, step, key.EndsWith("Mb", StringComparison.Ordinal) ? "MB" : "ms", SendTiming, hint) { Key = key });
            }
        }
        foreach (var timing in Timings)
            if (!Pending(timing.Key) && ClientRow.Number(audio, timing.Key) is { } value) timing.Load(value);
        AudioFixed = audio is { ValueKind: JsonValueKind.Object } a
            ? [.. a.EnumerateObject().Where(p => !live.Contains(p.Name)).Select(p => new ClientFact(p.Name, ClientsViewModel.Show(p.Value)))]
            : [];
        Resamplers = ClientRow.Property(r, "resamplers") is { ValueKind: JsonValueKind.Array } rs
            ? [.. rs.EnumerateArray().Select(x => x.GetString()).OfType<string>().Select(x => new SettingOption(x, x))] : [];
        _loading = true;
        SelectedResampler = Resamplers.FirstOrDefault(o => o.Value == ClientRow.Text(audio, "resampler"));
        _loading = false;
    }
    // The core checks the range and says which value it refused.
    private void SendTiming(StepValue timing) =>
        SendSoon(timing.Key, () => Patch("core/audio", new Dictionary<string, object> { [timing.Key] = (long)timing.Value }));

    // --- Resampler ----------------------------------------------------------------------------------------------
    [ObservableProperty] private IReadOnlyList<SettingOption> _resamplers = [];
    [ObservableProperty] private SettingOption? _selectedResampler;
    [ObservableProperty] private string _resamplerNote = "";
    partial void OnSelectedResamplerChanged(SettingOption? value)
    {
        if (_loading || value is null) return;
        _ = Execute(async (api, ct) =>
        {
            var answer = await api.SendJsonAsync(HttpMethod.Put, "core/resampler", new { resampler = value.Value }, ct);
            var renegotiated = ClientRow.Property(answer, "renegotiated") is { ValueKind: JsonValueKind.Array } rooms && rooms.GetArrayLength() > 0
                ? $" Re-negotiating {string.Join(", ", rooms.EnumerateArray().Select(x => x.GetString()))}." : "";
            ResamplerNote = $"{value.Label} in use.{renegotiated}" + (ClientRow.Flag(answer, "variableRatio") == false ? " It cannot vary its ratio: no drift correction by resampling." : "");
            UpdateSummaries();
        });
    }

    // --- Logging ------------------------------------------------------------------------------------------------
    [ObservableProperty] private IReadOnlyList<SettingOption> _logLevels = [];
    [ObservableProperty] private SettingOption? _selectedLogLevel;
    private void ApplyLogging(JsonElement? l)
    {
        LogLevels = ClientRow.Property(l, "levels") is { ValueKind: JsonValueKind.Array } levels
            ? [.. levels.EnumerateArray().Select(x => x.GetString()).OfType<string>().Select(x => new SettingOption(x, char.ToUpperInvariant(x[0]) + x[1..]))] : [];
        _loading = true;
        SelectedLogLevel = LogLevels.FirstOrDefault(o => o.Value == ClientRow.Text(l, "level"));
        _loading = false;
    }
    partial void OnSelectedLogLevelChanged(SettingOption? value)
    {
        if (!_loading && value is not null) _ = SetLogLevelAsync(value.Value);
    }

    private async Task SetLogLevelAsync(string level)
    {
        await Patch("settings/logging", new { level }, HttpMethod.Put);
        UpdateSummaries();
    }

    private void UpdateSummaries()
    {
        foreach (var section in Sections)
            section.Summary = section.Key switch
            {
                App => (Shell.PlayNowKeepsQueue ? "Play now keeps the queue" : "Play now replaces the queue") + (Shell.ShowPerformance ? " · performance shown" : ""),
                Core => Cores.FirstOrDefault(c => c.Connected) is { } c ? $"{c.Id} · {c.Address}" : CoreNote,
                Playback => HasPlayback ? string.Join(" · ", new[] { GroupBooks ? "Books grouped" : "Books as tracks", $"sleep fade {SleepFade.Text}" }) : "",
                CoreAudio => Timings.FirstOrDefault(t => t.Key == "startDelayMs") is { } d ? $"Start delay {d.Text}" + (Timings.FirstOrDefault(t => t.Key == "memoryLimitMb") is { } m ? $" · memory {m.Text}" : "") : AudioNote,
                Resampler => SelectedResampler?.Label ?? "",
                _ => SelectedLogLevel?.Label ?? "",
            };
    }
}
