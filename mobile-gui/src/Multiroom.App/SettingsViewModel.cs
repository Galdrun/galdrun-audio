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

// A listener (GET users): removing one asks first what becomes of their likes, favourites, plays and book positions.
public sealed partial class ListenerRow(string name, string added) : ObservableObject
{
    public string Name { get; } = name;
    public string Added { get; } = added;
    [ObservableProperty] private bool _asking;
}

// The Settings page, as the web interface's (server-gui Settings) and in the style of a client's page: this app's own
// settings, then the server's: the core it uses, playback, the core's audio timings, its resampler and logging.
public sealed partial class SettingsViewModel : SectionedViewModel
{
    public const string App = "App", Core = "Server core", Playback = "Playback", CoreAudio = "Core audio", Resampler = "Resampler", Logging = "Logging",
        AiDefaults = "AI defaults", Proposals = "Proposals", Listeners = "Listeners";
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
            new(Listeners, "Listeners", "M 9,11 a 3.5,3.5 0 1,1 0.01,0 M 2.5,20 Q 3,14 9,14 Q 15,14 15.5,20 M 16,11 a 3,3 0 1,0 -1,-5.6 M 17.5,14.2 Q 21,15 21.5,20"),
            new(Proposals, "Proposals", "M 4,6 L 20,6 M 4,12 L 14,12 M 4,18 L 11,18 M 18,13 L 18,21 M 14,17 L 22,17"),
            new(AiDefaults, "AI defaults", "M12 3l1.8 4.7 4.7 1.8-4.7 1.8L12 16l-1.8-4.7L5.5 9.5l4.7-1.8z M19 15l.8 2.2 2.2.8-2.2.8L19 21l-.8-2.2-2.2-.8 2.2-.8z"),
            new(CoreAudio, "Core audio", "M 3,12 L 6,12 L 8,6 L 11,18 L 14,4 L 17,16 L 19,12 L 21,12"),
            new(Resampler, "Resampler", "M 12,21 a 9,9 0 1,1 0.01,0 M 12,12 L 17,7"),
            new(Logging, "Logging", "M 5,4 L 19,4 L 19,20 L 5,20 Z M 8,8 L 16,8 M 8,12 L 16,12 M 8,16 L 13,16"),
            new(Backup, "Backup", BackupIcon),
        ];
        SleepFade = new("Sleep fade", 0, 600, 5, "s", v => SendSoon("sleepFade", () => Patch("settings/playback", new { sleepFadeSeconds = (int)v.Value })),
            "When a sleep timer runs out, the zone fades out over this time and then stops (0: at once).");
        shell.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(ShellViewModel.PlayNowKeepsQueue) or nameof(ShellViewModel.ShowPerformance) or nameof(ShellViewModel.ShowAssistant) or nameof(ShellViewModel.ClearStopsPlaying)) UpdateSummaries(); };
        UpdateSummaries();
    }

    // The AI's sections show the Providers page's AI (Shell.ProviderSettings): read again when one opens.
    protected override void OnSectionOpened(string key)
    {
        if (key == Proposals) _ = AfterAi(Shell.ProviderSettings.OpenProposalsAsync());
        else if (key == AiDefaults) _ = AfterAi(Shell.ProviderSettings.LoadAiAsync());
        else if (key == Backup) { BackupPage = null; _ = LoadBackupPartsAsync(); }
    }
    private async Task AfterAi(Task read) { await read; UpdateSummaries(); }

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
        var users = await Read("users");
        ApplyPlayback(playback); ApplyCores(cores); ApplyAudio(audio); ApplyLogging(logging); ApplyListeners(users);
        await Shell.ProviderSettings.LoadAiAsync(api, ct);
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

    // --- Listeners: the people of the house (a name, no login); a room's listener is set on its client's page ----
    public ObservableCollection<ListenerRow> ListenerRows { get; } = [];
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddListenerCommand))] private string _newListener = "";
    [ObservableProperty] private bool _hasListeners;
    private void ApplyListeners(JsonElement? users)
    {
        ListenerRows.Clear();
        if (users is { ValueKind: JsonValueKind.Array } list)
            foreach (var user in list.EnumerateArray())
                if (ClientRow.Text(user, "name") is { } name)
                    ListenerRows.Add(new ListenerRow(name, DateTimeOffset.TryParse(ClientRow.Text(user, "added"), out var added)
                        ? $"Added {added.ToLocalTime():d}" : ""));
        HasListeners = ListenerRows.Count > 0;
    }
    private bool CanAddListener => NewListener.Trim().Length is > 0 and <= 40;
    [RelayCommand(CanExecute = nameof(CanAddListener))] private Task AddListenerAsync() => Execute(async (api, ct) =>
    {
        await api.AddUserAsync(NewListener.Trim(), ct);
        NewListener = "";
        await ReadListenersAsync(api, ct);
    });
    // Remove asks once (the row offers to move their marks to the household or delete them); only one row asks.
    [RelayCommand] private void AskRemoveListener(ListenerRow row) { foreach (var other in ListenerRows) other.Asking = other == row && !row.Asking; }
    [RelayCommand] private Task KeepListenerData(ListenerRow row) => RemoveListener(row, keep: true);
    [RelayCommand] private Task DeleteListenerData(ListenerRow row) => RemoveListener(row, keep: false);
    private Task RemoveListener(ListenerRow row, bool keep) => Execute(async (api, ct) =>
    {
        await api.RemoveUserAsync(row.Name, keep, ct);
        await ReadListenersAsync(api, ct);
    });
    private async Task ReadListenersAsync(MultiroomClient api, CancellationToken ct)
    {
        ApplyListeners((await api.UsersAsync(ct)).Clone());
        UpdateSummaries();
    }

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
    // Default: the core's own (server-core/include/config/ServerConfig.h, AudioConfig); keep them in step.
    private static readonly Dictionary<string, (string Label, double Min, double Max, double Step, string Hint, double Default)> TimingRanges = new()
    {
        // The core's limits (server-core ServerConfig.cpp validate): a start under 300 ms reaches a room late; a pause
        // is never later than a start; the minimum start buffer is at most the target.
        ["startDelayMs"] = ("Start delay", 300, 3000, 10, "How far ahead a start or stop is placed, so every room acts on the same sample.", 1000),
        ["pauseDelayMs"] = ("Pause delay", 10, 2000, 10, "How far ahead a pause is placed: how long until it is heard (at most the start delay).", 100),
        ["minimumStartBufferMs"] = ("Minimum start buffer", 20, 5000, 10, "What every room must hold before a start (up to the target buffer).", 1000),
        ["clientReadyTimeoutMs"] = ("Client ready timeout", 100, 60000, 100, "How long the first start waits for a room whose device is still opening.", 5000),
        ["seekFlushLeadMs"] = ("Seek flush lead", 10, 5000, 10, "How far past what is audible a seek cuts.", 100),
        ["seekFillLeadMs"] = ("Seek fill lead", 0, 5000, 10, "How long after the cut the seeked audio is heard.", 150),
        ["memoryLimitMb"] = ("Memory limit", 8, 4096, 8, "The ceiling over every zone's audio memory.", 128),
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
                var (label, min, max, step, hint, _) = TimingRanges.TryGetValue(key, out var range) ? range : (key, 0, 10000, 1, "", 0);
                if (key == "memoryLimitMb" && ClientRow.Property(r, "memoryLimit") is { } limit)
                {
                    min = ClientRow.Number(limit, "minMb") ?? min;
                    max = Math.Min(ClientRow.Number(limit, "maxMb") ?? max, 4096);
                    hint += $" {ClientRow.Number(limit, "usedMb"):0} MB in use.";
                }
                if (key == "minimumStartBufferMs" && ClientRow.Number(audio, "targetBufferMs") is { } target) max = target;
                Timings.Add(new StepValue(label, min, max, step, key.EndsWith("Mb", StringComparison.Ordinal) ? "MB" : "ms", SendTiming, hint) { Key = key });
            }
        }
        foreach (var timing in Timings)
            if (!Pending(timing.Key) && ClientRow.Number(audio, timing.Key) is { } value) timing.Load(value);
        // The keys the core saves for its next start (none from a core before them). The words and the sample rate
        // are choices; the rest are sliders. The resampler has its own section.
        var restart = ClientRow.Property(r, "restart") is { ValueKind: JsonValueKind.Array } rk ? rk.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToArray() : [];
        var numeric = restart.Where(RestartRanges.ContainsKey).ToArray();
        if (!RestartValues.Select(t => t.Key).SequenceEqual(numeric))
        {
            RestartValues.Clear();
            foreach (var key in numeric)
            {
                var (label, min, max, step, unit, hint) = RestartRanges[key];
                RestartValues.Add(new StepValue(label, min, max, step, unit, SendTiming, hint) { Key = key });
            }
        }
        foreach (var value in RestartValues)
            if (!Pending(value.Key) && ClientRow.Number(audio, value.Key) is { } v) value.Load(v);
        _loading = true;
        SampleRates = restart.Contains("maxSampleRate") && ClientRow.Number(audio, "maxSampleRate") is { } rate
            ? [.. new[] { 48000d, 96000, 192000, 384000, 768000 }.Append(rate).Distinct().Order().Select(x => new SettingOption($"{x:0}", $"{x / 1000:0.#} kHz"))] : [];
        SelectedSampleRate = SampleRates.FirstOrDefault(o => o.Value == $"{ClientRow.Number(audio, "maxSampleRate"):0}");
        HouseAudioControls = restart.Contains("audioControl") ? [new("auto", "Auto"), new("bitPerfect", "Bit-perfect")] : [];
        SelectedHouseAudioControl = HouseAudioControls.FirstOrDefault(o => o.Value == ClientRow.Text(audio, "audioControl"));
        Dithers = restart.Contains("dither") ? [new("off", "Off"), new("tpdf", "TPDF")] : [];
        SelectedDither = Dithers.FirstOrDefault(o => o.Value == ClientRow.Text(audio, "dither"));
        _loading = false;
        var pending = ClientRow.Property(r, "restartPending") is { ValueKind: JsonValueKind.Array } pk ? pk.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToArray() : [];
        RestartNote = pending.Length > 0 ? $"Saved, not in use yet: {string.Join(", ", pending)}. Restart the core to use them." : "";
        HasRestartSettings = restart.Length > 0;
        AudioFixed = audio is { ValueKind: JsonValueKind.Object } a
            ? [.. a.EnumerateObject().Where(p => !live.Contains(p.Name) && !restart.Contains(p.Name) && p.Name != "resampler").Select(p => new ClientFact(p.Name, ClientsViewModel.Show(p.Value)))]
            : [];
        Resamplers = ClientRow.Property(r, "resamplers") is { ValueKind: JsonValueKind.Array } rs
            ? [.. rs.EnumerateArray().Select(x => x.GetString()).OfType<string>().Select(x => new SettingOption(x, x))] : [];
        _loading = true;
        SelectedResampler = Resamplers.FirstOrDefault(o => o.Value == ClientRow.Text(audio, "resampler"));
        _loading = false;
    }
    // Every timing back to the core's default, in one patch; asked once more first.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DefaultsLabel))] private bool _confirmDefaults;
    public string DefaultsLabel => ConfirmDefaults ? "Sure? Set every timing to its default" : "Set defaults";
    [RelayCommand] private Task SetAudioDefaultsAsync()
    {
        if (!ConfirmDefaults) { ConfirmDefaults = true; return Task.CompletedTask; }
        ConfirmDefaults = false;
        var body = Timings.Where(t => TimingRanges.ContainsKey(t.Key)).ToDictionary(t => t.Key, t => (object)(long)TimingRanges[t.Key].Default);
        if (body.Count == 0) return Task.CompletedTask;
        return Execute(async (api, ct) =>
        {
            await api.SendJsonAsync(HttpMethod.Patch, "core/audio", body, ct);
            ApplyAudio((await api.JsonAsync("core/audio", ct)).Clone());
            UpdateSummaries();
        });
    }
    // The core checks every value (and how they fit together) and says which it refused; the sliders then show what
    // the core runs, not the refused value.
    private void SendTiming(StepValue timing) =>
        SendSoon(timing.Key, () => Execute(async (api, ct) =>
        {
            try { await api.SendJsonAsync(HttpMethod.Patch, "core/audio", new Dictionary<string, object> { [timing.Key] = (long)timing.Value }, ct); }
            finally
            {
                Settled(timing.Key);
                ApplyAudio((await api.JsonAsync("core/audio", CancellationToken.None)).Clone());
                UpdateSummaries();
            }
        }));

    // --- Core audio used after a restart: saved to the core's config file at once ------------------------------
    public ObservableCollection<StepValue> RestartValues { get; } = [];
    // The core's limits (server-core ServerConfig.cpp validate); the core checks them again.
    private static readonly Dictionary<string, (string Label, double Min, double Max, double Step, string Unit, string Hint)> RestartRanges = new()
    {
        ["maxChannels"] = ("Max channels", 1, 8, 1, "ch", "The most channels a zone plays; sizes the audio memory."),
        ["packetDurationMs"] = ("Packet duration", 1, 200, 1, "ms", "The length of one audio packet."),
        ["targetBufferMs"] = ("Target buffer", 100, 30000, 100, "ms", "The prebuffer every room is paced to (at least the minimum start buffer)."),
        ["driftWindowMs"] = ("Drift window", 1000, 300000, 1000, "ms", "How long a window the drift of a room is measured over."),
        ["correctionLimitPpm"] = ("Correction limit", 1, 10000, 10, "ppm", "How far drift correction may reach once a room is in step."),
        ["convergenceLimitPpm"] = ("Convergence limit", 1, 10000, 10, "ppm", "How far it may reach while a room first converges (at least the correction limit)."),
    };
    [ObservableProperty] private bool _hasRestartSettings;
    [ObservableProperty] private string _restartNote = "";
    [ObservableProperty] private IReadOnlyList<SettingOption> _sampleRates = [];
    [ObservableProperty] private SettingOption? _selectedSampleRate;
    [ObservableProperty] private IReadOnlyList<SettingOption> _houseAudioControls = [];
    [ObservableProperty] private SettingOption? _selectedHouseAudioControl;
    [ObservableProperty] private IReadOnlyList<SettingOption> _dithers = [];
    [ObservableProperty] private SettingOption? _selectedDither;
    partial void OnSelectedSampleRateChanged(SettingOption? value) => SendRestartChoice("maxSampleRate", value is null ? null : long.Parse(value.Value, System.Globalization.CultureInfo.InvariantCulture));
    partial void OnSelectedHouseAudioControlChanged(SettingOption? value) => SendRestartChoice("audioControl", value?.Value);
    partial void OnSelectedDitherChanged(SettingOption? value) => SendRestartChoice("dither", value?.Value);
    private void SendRestartChoice(string key, object? value)
    {
        if (_loading || value is null) return;
        _ = Execute(async (api, ct) =>
        {
            try { await api.SendJsonAsync(HttpMethod.Patch, "core/audio", new Dictionary<string, object> { [key] = value }, ct); }
            finally { ApplyAudio((await api.JsonAsync("core/audio", CancellationToken.None)).Clone()); }
        });
    }
    // Restarts the core so it uses what was saved; asked once more first.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RestartLabel))] private bool _confirmRestart;
    public string RestartLabel => ConfirmRestart ? "Sure? Every zone stops for a few seconds" : "Restart core";
    [RelayCommand] private Task RestartCoreAsync()
    {
        if (!ConfirmRestart) { ConfirmRestart = true; return Task.CompletedTask; }
        ConfirmRestart = false;
        return Execute(async (api, ct) =>
        {
            await api.SendJsonAsync(HttpMethod.Post, "core/restart", null, ct);
            RestartNote = "The core is restarting; its settings show again once it is back.";
            _ = AwaitRestartAsync(api);
        });
    }
    // Reads the core's audio settings until the restarted core answers with nothing pending (the old one may still
    // answer at first), for up to RestartWait; then shows what it answered last, which replaces the note.
    public TimeSpan RestartWait { get; init; } = TimeSpan.FromSeconds(30);
    private async Task AwaitRestartAsync(MultiroomClient api)
    {
        JsonElement? last = null;
        for (var waited = TimeSpan.Zero; waited < RestartWait; waited += TimeSpan.FromSeconds(1))
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            try { last = (await api.JsonAsync("core/audio", CancellationToken.None)).Clone(); }
            catch (Exception e) when (e is ApiException or HttpRequestException or TaskCanceledException) { continue; } // Not back yet.
            if (ClientRow.Property(last, "restartPending") is not { ValueKind: JsonValueKind.Array } p || p.GetArrayLength() == 0) break;
        }
        ApplyAudio(last);
        UpdateSummaries();
    }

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
            ResamplerNote = (renegotiated + (ClientRow.Flag(answer, "variableRatio") == false ? " It cannot vary its ratio: no drift correction by resampling." : "")).Trim();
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
                App => (Shell.PlayNowKeepsQueue ? "Play now keeps the queue" : "Play now replaces the queue") + (Shell.ClearStopsPlaying ? " · Clear stops the music" : "") + (Shell.ShowPerformance ? " · performance shown" : "") + (Shell.ShowAssistant ? " · talk to Galdrun" : ""),
                Core => Cores.FirstOrDefault(c => c.Connected) is { } c ? $"{c.Id} · {c.Address}" : CoreNote,
                Playback => HasPlayback ? string.Join(" · ", new[] { GroupBooks ? "Books grouped" : "Books as tracks", $"sleep fade {SleepFade.Text}" }) : "",
                CoreAudio => Timings.FirstOrDefault(t => t.Key == "startDelayMs") is { } d ? $"Start delay {d.Text}" + (Timings.FirstOrDefault(t => t.Key == "memoryLimitMb") is { } m ? $" · memory {m.Text}" : "") : AudioNote,
                Resampler => SelectedResampler?.Label ?? "",
                // The Providers page's AI, made after this page (none yet while the shell is built).
                AiDefaults => Shell.ProviderSettings?.AiDefaultsSummary ?? "",
                Proposals => Shell.ProviderSettings?.ProposalsSummary ?? "",
                Backup => "Save playlists, favourites, settings and the rooms' setup to a file, or restore them",
                Listeners => ListenerRows.Count == 0 ? "Only the household" : string.Join(", ", ListenerRows.Select(r => r.Name)),
                _ => SelectedLogLevel?.Label ?? "",
            };
    }
}
