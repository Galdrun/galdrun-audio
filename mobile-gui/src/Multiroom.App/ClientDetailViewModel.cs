using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// A choice in one of the page's pickers: what is sent, and what is shown. Text is the key of a text (Loc) or a name
// of its own (Loc.T gives that back); shown, the label follows the language.
public sealed record SettingOption(string Value, string Text) : System.ComponentModel.INotifyPropertyChanged
{
    public string Label => Loc.T(Text);
    // Watched only while something shows it: a list nobody shows costs nothing.
    private System.ComponentModel.PropertyChangedEventHandler? _changed;
    private Action? _relocalize;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged
    {
        add { if (_relocalize is null) Loc.Watch(_relocalize = () => _changed?.Invoke(this, new(nameof(Label)))); _changed += value; }
        remove => _changed -= value;
    }
    public bool Equals(SettingOption? other) => other is not null && Value == other.Value && Text == other.Text;
    public override int GetHashCode() => HashCode.Combine(Value, Text);
}
// A feature of the client's device on the Capabilities page, marked where it has it.
public sealed record ClientFeature(string Title, string Detail, bool Available);
// A sample rate of the Capabilities grid: one mark per SampleTypes column, lit where the device plays it.
public sealed record FormatRow(string Rate, bool Preferred, IReadOnlyList<bool> Types);
// A row of the client page's overview: a section and a line of what it holds; a tap opens the section.
// Title is the key of its text (Loc), or a name of its own; it follows the language.
public sealed partial class ClientSection : ObservableObject
{
    private readonly string _title;
    private readonly Action _relocalize;
    public ClientSection(string key, string title, string icon)
    {
        Key = key; _title = title; Icon = icon;
        Loc.Watch(_relocalize = () => OnPropertyChanged(nameof(Title)));
    }
    public string Key { get; }
    public string Title => Loc.T(_title);
    public string Icon { get; }
    // Kept up to date in place (once a second for Sync & buffer and Diagnostics), its row staying as it is.
    [ObservableProperty] private string _summary = "";
}
// A measure of Sync & buffer: its latest value and its values over the samples read while the page is open (the
// rooms.sync event, once a second); Off dims one the room is not given (applied ppm on an uncorrected room).
public sealed record ClientFigure(string Label, string Value, IReadOnlyList<double> Points, bool Off = false, string? Detail = null);
// A line of Diagnostics: what it is and its value, warn where it needs a look.
public sealed record ClientFact(string Label, string Value, bool Warn = false);
// A setting as wanted, as sent (the zone's volume and mute applied) and as the core has it; Differs where the core's
// is not what was sent.
public sealed record SettingRow(string Setting, string Desired, string Effective, string Core, bool Differs);

// One client's page, as the web interface's room page (server-gui roomSettings): a header with its picture, name,
// state, zone, volume and actions, and its settings in sections, each opened as a page of its own (Section). The
// room comes from the session's snapshots (ClientsViewModel.Update), the device's own settings are read when Device
// opens. The equalizer is only switched on or off here; its curve and the buttons are set in the web interface.
public sealed partial class ClientDetailViewModel(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute,
    Func<Func<MultiroomClient, CancellationToken, Task>, Task>? read = null) : ObservableObject
{
    // Reads end with the page and keep no other request waiting (a scan takes half a minute); the client is asked one at
    // a time.
    private readonly Func<Func<MultiroomClient, CancellationToken, Task>, Task> _read = read ?? execute;
    private readonly SemaphoreSlim _reads = new(1);
    private Task ReadAsync(Func<MultiroomClient, string, CancellationToken, Task> action) => Client is not { } client ? Task.CompletedTask : _read(async (api, ct) =>
    {
        await _reads.WaitAsync(ct);
        try { await action(api, client, ct); }
        finally { _reads.Release(); }
    });
    // A change goes to the client shown when it was made, whichever is open by the time its turn comes.
    private Task Change(Func<MultiroomClient, string, CancellationToken, Task> action) =>
        Client is not { } client ? Task.CompletedTask : execute((api, ct) => action(api, client, ct));
    // Its texts read again in another language (the shell, on a change).
    internal void Relocalize() => OnPropertyChanged(string.Empty);
    public const string Audio = "Audio", Equalizer = "Equalizer", Sync = "Sync & buffer", Device = "Device",
        Listening = "Listening", Capabilities = "Capabilities", Diagnostics = "Diagnostics", Updates = "Updates";
    public static IReadOnlyList<SettingOption> AudioControls { get; } = [new("auto", "Option.Auto"), new("bitPerfect", "Option.ForceBitPerfect")];
    public static IReadOnlyList<SettingOption> VolumeControls { get; } =
        [new("auto", "Option.Auto"), new("hardware", "Option.Hardware"), new("software", "Option.Software"), new("disabled", "Option.Disabled")];
    public static IReadOnlyList<SettingOption> DriftCorrections { get; } =
        [new("auto", "Option.Auto"), new("resampling", "Option.Resampling"), new("hardwareClock", "Option.HardwareClock")];
    public static IReadOnlyList<SettingOption> EthernetSpeeds { get; } =
        [new("auto", "Option.Auto"), new("10", "10 Mbps"), new("100", "100 Mbps")];
    // The idle delays a slider offers, in minutes; 0 switches one off.
    public static IReadOnlyList<int> IdleMinutes { get; } = [0, 5, 10, 15, 20, 30, 45, 60, 90, 120, 180, 240, 360, 480, 720, 1440];
    public static double IdleSteps => IdleMinutes.Count - 1;
    public static IReadOnlyList<SettingOption> BluetoothQualities { get; } = [new("high", "Option.High"), new("medium", "Option.Medium"), new("low", "Option.Low")];

    // The page was left for good (the room was forgotten).
    public event Action? Closed;
    private RoomView? _room;
    private bool _applying;
    // A UPnP speaker: its client runs on the server and plays on one fixed output at its own pace. Only what acts on
    // the sound or on the room is offered; the client's own output, timing and device settings do nothing for it.
    public bool IsUpnp => Row?.PlaysUpnp == true;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Heading))] private ClientRow? _row;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Heading), nameof(SectionIcon), nameof(IsOverview), nameof(IsAudio), nameof(IsEqualizer), nameof(IsSync),
        nameof(IsDevice), nameof(IsListening), nameof(IsCapabilities), nameof(IsDiagnostics), nameof(IsNetwork), nameof(IsBluetooth), nameof(IsButtons),
        nameof(IsUpdates))] private string? _section;
    public bool IsButtons => Section == Buttons;
    public bool IsNetwork => Section == Network;
    public bool IsBluetooth => Section == Bluetooth;
    partial void OnSectionChanged(string? value) { if (value != Bluetooth) _bluetoothPollTimer?.Stop(); ConfirmNetwork = false; ConfirmRestart = false; }
    public string Heading => Section is { } key ? Sections.FirstOrDefault(s => s.Key == key)?.Title ?? key : Row?.Name ?? Loc.T("Page.Client");
    public string SectionIcon => Sections.FirstOrDefault(s => s.Key == Section)?.Icon ?? "";
    public bool IsOverview => Section is null;
    public bool IsAudio => Section == Audio;
    public bool IsEqualizer => Section == Equalizer;
    public bool IsSync => Section == Sync;
    public bool IsDevice => Section == Device;
    public bool IsListening => Section == Listening;
    public bool IsCapabilities => Section == Capabilities;
    public bool IsDiagnostics => Section == Diagnostics;
    public bool IsUpdates => Section == Updates;
    // Reads the Updates page's rows again (ClientsViewModel.Updates): the section shows this client's (Row.Update,
    // Row.KernelUpdate), polled while one updates.
    public Func<Task>? ReadUpdates { get; set; }
    // A section read from the client or the server when it opens shows a spinner over the page until all of it is in.
    [RelayCommand] private void OpenSection(string key)
    {
        Section = key;
        if (key == Device) _ = Loading(LoadDeviceAsync(), ReadAsync((api, client, ct) => ReadFirmwareAsync(api, client, ct, "getCpu", "getSsh", "getActive", "getLeds")));
        if (key == Audio && !IsUpnp) _ = Loading(ReadAsync((api, client, ct) => ReadFirmwareAsync(api, client, ct, "getDac", "getAudioProfile")));
        if (key == Network) _ = OpenNetworkAsync();
        if (key == Bluetooth) _ = Loading(LoadDeviceAsync(), ReadAsync((api, client, ct) => ReadFirmwareAsync(api, client, ct, "getBluetooth")));
        if (key == Listening) _ = Loading(LoadListenersAsync());
        if (key == Equalizer) _ = Loading(Eq.LoadProfilesAsync());
        if (key == Updates && ReadUpdates is { } read) _ = Loading(ReadAndSummarize(read));
        async Task ReadAndSummarize(Func<Task> read) { await read(); UpdateSummaries(); }
    }
    // The settings, then a Wi-Fi scan in the background (only its Scan button waits) where the client has a radio.
    private async Task OpenNetworkAsync()
    {
        await Loading(ReadAsync((api, client, ct) => ReadFirmwareAsync(api, client, ct, "getNetwork")));
        if (Section == Network && HasNetwork && WifiRadios.Count > 1 && ScanWifiCommand.CanExecute(null)) await ScanWifiCommand.ExecuteAsync(null);
    }
    private int _loads;
    [ObservableProperty] private bool _isSectionLoading;
    private async Task Loading(params Task[] reads)
    {
        _loads++; IsSectionLoading = true;
        try { await Task.WhenAll(reads); }
        finally { if (--_loads == 0) IsSectionLoading = false; }
    }

    public string? Client { get; private set; }
    public bool HasRoom => _room is not null;
    public bool Connected => _room?.Actual?.Connected == true;
    // Switched off: the page has its Active switch and nothing else.
    [ObservableProperty] private bool _isInactive;
    partial void OnIsInactiveChanged(bool value)
    {
        if (!value) return;
        Section = null;
        _ = ReadAsync((api, client, ct) => ReadFirmwareAsync(api, client, ct, "getActive"));
    }
    public string OfflineNote => IsInactive ? "" : _room is null ? Loc.T("ClientDetail.OfflineNoRoom")
        : _room.Actual is null ? Loc.T("ClientDetail.OfflineNeverReported")
        : Connected ? "" : Loc.T("ClientDetail.OfflineNotConnected");
    public bool HasOfflineNote => OfflineNote.Length > 0;
    [ObservableProperty] private IReadOnlyList<ClientSection> _sections = [];
    // The rows, made once while the client has a room, their lines set anew with every snapshot and every second's
    // figures.
    private void UpdateSummaries()
    {
        if (_room is null) { Sections = []; return; }
        // Buttons & encoders only for a client that has any: the rows made anew when that changes.
        if (Sections.Count == 0 || Sections.Any(s => s.Key == Buttons) != HasInputs || Sections.Any(s => s.Key == Device) == IsUpnp)
        {
            ClientSection[] all =
            [
                new(Audio, "ClientDetail.Section.Audio", "M 3,9 L 7,9 L 12,4 L 12,20 L 7,15 L 3,15 Z M 16,8.5 Q 19,12 16,15.5"),
                new(Equalizer, "ClientDetail.Section.Equalizer", "M 4,6 L 20,6 M 4,12 L 20,12 M 4,18 L 20,18 M 9,4 L 9,8 M 15,10 L 15,14 M 7,16 L 7,20"),
                new(Sync, "ClientDetail.Section.Sync", "M 12,21 a 8,8 0 1,0 0,-16 a 8,8 0 1,0 0,16 Z M 12,9 L 12,13 L 15,15 M 10,2 L 14,2"),
                new(Device, "ClientDetail.Section.Device", "M 6,3 L 18,3 L 18,21 L 6,21 Z M 12,8 m -1.5,0 a 1.5,1.5 0 1,0 3,0 a 1.5,1.5 0 1,0 -3,0 M 12,15 m -3,0 a 3,3 0 1,0 6,0 a 3,3 0 1,0 -6,0"),
                // A turning arrow around an arrow up: a newer version.
                new(Updates, "ClientDetail.Section.Updates", "M 20,12 A 8,8 0 1,1 17.66,6.34 L 20,8.5 M 20,4 L 20,8.5 L 15.5,8.5 M 12,16 L 12,8.5 M 9,11.5 L 12,8.5 L 15,11.5"),
                new(Network, "ClientDetail.Section.Network", "M 2,8 a 16,16 0 0,1 20,0 M 5,12 a 11,11 0 0,1 14,0 M 8,16 a 6,6 0 0,1 8,0 M 12,20 L 12.01,20"),
                new(Bluetooth, "ClientDetail.Section.Bluetooth", "M 7,7 L 17,17 L 12,22 L 12,2 L 17,7 L 7,17"),
                .. HasInputs ? [new ClientSection(Buttons, "ClientDetail.Section.Buttons", "M 4,5 L 20,5 L 20,19 L 4,19 Z M 9,12 m -2.5,0 a 2.5,2.5 0 1,0 5,0 a 2.5,2.5 0 1,0 -5,0 M 15,9.5 L 17,9.5 M 15,14.5 L 17,14.5")] : Array.Empty<ClientSection>(),
                new(Listening, "ClientDetail.Section.Listening", "M 9,11 a 3.5,3.5 0 1,0 0,-7 a 3.5,3.5 0 1,0 0,7 Z M 3,20 Q 3,14 9,14 Q 15,14 15,20 M 16,4.5 a 3.2,3.2 0 0,1 0,6.2 M 18,14.5 Q 21,15.5 21,20"),
                new(Capabilities, "ClientDetail.Section.Capabilities", "M 7,7 L 17,7 L 17,17 L 7,17 Z M 10,3 L 10,7 M 14,3 L 14,7 M 10,17 L 10,21 M 14,17 L 14,21 M 3,10 L 7,10 M 3,14 L 7,14 M 17,10 L 21,10 M 17,14 L 21,14"),
                new(Diagnostics, "ClientDetail.Section.Diagnostics", "M 3,12 L 7,12 L 10,5 L 14,19 L 17,12 L 21,12"),
            ];
            Sections = IsUpnp ? [.. all.Where(s => s.Key is Audio or Equalizer or Buttons or Listening or Diagnostics)] : all;
            if (Section is { } open && Sections.All(s => s.Key != open)) Section = null;
        }
        var a = _room.Actual;
        foreach (var section in Sections)
            section.Summary = section.Key switch
            {
                Audio when IsUpnp => $"{Loc.T("ClientDetail.MaxVolume")}: {MaxVolumeText}",
                Audio => string.Join(" · ", new[] { SelectedAudioDevice?.Label, BitPerfectNote }.Where(t => !string.IsNullOrEmpty(t))),
                Equalizer => Loc.T(Eq.Enabled ? "Common.On" : "Common.Off"),
                Sync => Figures.Count > 0 ? $"{Figures[0].Value} · {Figures.First(f => f.Label == Loc.T("Fig.Buffer")).Value}" : Loc.T("ClientDetail.MeasuredWhileConnected"),
                Device => Loc.T("ClientDetail.DeviceSummary") + (CpuSpeed is { } cpu ? $" · {cpu.Value} MHz" : ""),
                Updates => UpdatesSummary(),
                Network => WifiNote.Length > 0 ? WifiNote : Loc.T("ClientDetail.NetworkSummary"),
                Bluetooth => HasHeadphones ? Headphones : Loc.T("ClientDetail.BluetoothSummary"),
                Buttons => Inputs.Count == 1 ? Loc.T("ClientDetail.OneInput") : Loc.T("ClientDetail.Inputs", Inputs.Count),
                Listening => Listener.Length > 0 ? Listener : Loc.T("ClientDetail.Household"),
                Capabilities => string.Join(" · ", Features.Where(f => f.Available).Select(f => f.Title)) is { Length: > 0 } has ? has : FormatNote,
                _ => a?.NotReadyReason is { } notReady ? Loc.T("ClientDetail.NotReady", notReady) : DiagnosticsSummary(),
            };
    }

    private string UpdatesSummary()
    {
        if (Row?.Update is not { } client) return Loc.T("ClientDetail.UpdatesSummary");
        var available = client.CanUpdate || Row.KernelUpdate?.CanUpdate == true;
        return string.Join(" · ", new[] { client.Detail, Row.KernelUpdate?.Detail is { Length: > 0 } kernel ? Loc.T("ClientDetail.KernelVersion", kernel) : null, available ? Loc.T("ClientDetail.UpdateAvailable") : null }.Where(t => !string.IsNullOrEmpty(t)));
    }

    public void Open(string client, ClientRow? row, RoomView? room)
    {
        if (client != Client)
        {
            // What still waits to go goes to the client it was set for, and its held values with it.
            Eq.Leave();
            var waiting = _sends.Values.ToArray();
            _sends.Clear(); _heldUntil.Clear(); _choices.Clear();
            foreach (var (timer, send) in waiting) { timer.Dispose(); _ = send(); }
            Client = client; Section = null; Sections = []; IsRenaming = false; ConfirmForget = false;
            _device.Clear(); DeviceNote = ""; Listeners = []; _live = null; _history.Clear(); _liveSystem = null; _systemHistory.Clear();
            _firmware.Clear(); WifiNetworks = []; IsInactive = false; FirmwareChanged();
        }
        Apply(row, room);
    }

    internal void Apply(ClientRow? row, RoomView? room)
    {
        Row = row; _room = room;
        IsInactive = row?.Inactive == true;
        _firmwareApplying = true;
        try { ApplyActive(); }
        finally { _firmwareApplying = false; }
        var a = room?.Actual; var d = room?.Desired; var s = a?.Settings;
        _applying = true;
        try
        {
            CanWake = a?.PowerState == "sleep"; CanForget = room is not null && (!Connected || row?.IsUpnp == true);
            if (!CanForget) ConfirmForget = false;

            // Audio.
            var devices = IsUpnp ? null : ClientRow.Property(a?.AudioDevices, "devices");
            _audioDevicesSeen = a?.AudioDevices?.GetRawText() ?? "";
            var configured = ClientRow.Text(a?.AudioDevices, "configured") ?? "";
            var selected = ClientRow.Text(a?.AudioDevices, "selected");
            // Taken before the lists are set anew, which clears what is selected in them.
            var (pickedDevice, pickedListener) = (Pending("audioDevice") ? SelectedAudioDevice?.Value : null, Pending("listener") ? SelectedListener?.Value : null);
            string NameOf(string? id) => devices?.ValueKind == JsonValueKind.Array
                ? devices.Value.EnumerateArray().Where(x => ClientRow.Text(x, "id") == id).Select(x => ClientRow.Text(x, "name")).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? id ?? ""
                : id ?? "";
            IReadOnlyList<SettingOption> audioDevices = devices?.ValueKind == JsonValueKind.Array
                ? [new SettingOption("", Loc.T("ClientDetail.SystemDefault") + (configured == "" && selected is { Length: > 0 } ? $" ({NameOf(selected)})" : "")),
                    .. devices.Value.EnumerateArray().Select(x => new SettingOption(ClientRow.Text(x, "id") ?? "",
                        (ClientRow.Text(x, "name") is { Length: > 0 } n ? n : ClientRow.Text(x, "id") ?? "") + (ClientRow.Flag(x, "isDefault") == true ? Loc.T("ClientDetail.IsSystemDefault") : "")))]
                : [];
            if (!Same(audioDevices, AudioDevices)) AudioDevices = audioDevices;
            SelectedAudioDevice = AudioDevices.FirstOrDefault(o => o.Value == (pickedDevice ?? configured));
            AudioDeviceNote = devices is null ? "" : configured != "" && selected != configured
                ? Loc.T("ClientDetail.DeviceMissing", selected is { Length: > 0 } ? NameOf(selected) : Loc.T("ClientDetail.Nothing"))
                : string.IsNullOrEmpty(selected) ? Loc.T("ClientDetail.NoOutputDevice") : "";
            HasBuffer = !IsUpnp && a?.BufferMs is not null;
            if (!Pending("buffer")) BufferMs = a?.BufferMs ?? 0;
            var vc = a?.VolumeControl;
            if (!Pending("volumeControl")) SelectedVolumeControl = IsUpnp ? null : VolumeControls.FirstOrDefault(o => o.Value == ClientRow.Text(vc, "configured"));
            VolumeControlNote = ClientRow.Text(vc, "effective") is { } effective
                ? $"→ {Label(VolumeControls, effective)}" + (ClientRow.Text(vc, "reason") is { } why ? $" ({why})" : "") : "";
            HasNormalization = ClientRow.Flag(vc, "normalization") is not null;
            if (!Pending("normalization")) Normalization = ClientRow.Flag(vc, "normalization") == true;
            var dc = a?.DriftCorrection;
            HasDriftCorrection = !IsUpnp && ClientRow.Text(dc, "mode") is not null;
            if (!Pending("driftCorrection")) SelectedDriftCorrection = DriftCorrections.FirstOrDefault(o => o.Value == ClientRow.Text(dc, "mode"));
            DriftCorrectionNote = "→ " + (ClientRow.Text(dc, "actuator") switch { "hardwareClock" => Loc.T("ClientDetail.DriftHardwareClock"), "resampling" => Loc.T("ClientDetail.DriftResampling"), _ => Loc.T("ClientDetail.DriftNone") })
                + (ClientRow.Text(dc, "disabledBy") is { } off && ClientRow.Flag(dc, "requested") == true && ClientRow.Flag(dc, "active") != true ? $": {off}" : "");
            var audioControl = d?.AudioControl ?? ClientRow.Text(s, "audioControl") ?? "auto";
            if (!Pending("audioControl")) SelectedAudioControl = AudioControls.FirstOrDefault(o => o.Value == audioControl);
            var bitPerfect = ClientRow.BitPerfect(a);
            BitPerfectNote = a?.Plan is not { } plan ? "" : bitPerfect == true
                ? Loc.T(plan.DriftActuator == "hardwareClock" ? "ClientDetail.BitPerfectClock" : "ClientDetail.BitPerfect")
                : ClientRow.Unsynchronized(a) ? Loc.T("Upnp.NotBitPerfect")
                : audioControl == "bitPerfect" ? Loc.T("Option.ForceBitPerfect") : plan.BitPerfect ? Loc.T("ClientDetail.NotBitPerfectVolume") : Loc.T("ClientDetail.Resampled", plan.Reason);
            IsStrict = audioControl == "bitPerfect";

            Eq.Apply(d?.Equalizer ?? ClientRow.Property(s, "equalizer"), a?.Plan, room?.Client ?? "");

            // Sync & buffer.
            UpdateFigures();
            if (!Pending("maxVolume")) MaxVolumeDb = d?.MaxVolumeDb ?? 0;
            if (!Pending("latency")) OutputLatencyMs = (double?)(d?.OutputLatencyMs ?? (ulong?)ClientRow.Number(s, "outputLatencyMs")) ?? 0;

            // Listening.
            Listener = pickedListener ?? room?.User ?? "";
            if (Listeners.All(o => o.Value != Listener)) Listeners = [.. Listeners, new(Listener, ListenerLabel(Listener))];
            SelectedListener = Listeners.First(o => o.Value == Listener);

            ApplyCapabilities(a);
            ApplyInputs();
            UpdateDiagnostics();

            UpdateSummaries();
        }
        finally { _applying = false; }
        foreach (var property in new[] { nameof(IsUpnp), nameof(HasRoom), nameof(Connected), nameof(OfflineNote), nameof(HasOfflineNote) }) OnPropertyChanged(property);
    }
    // A list is set anew only when its content changed: a new list rebuilds its controls, and snapshots come several
    // times a second while the room's volume is dragged.
    private static bool Same<T>(IReadOnlyList<T> a, IReadOnlyList<T> b, Func<T, T, bool>? equal = null) =>
        a.Count == b.Count && (equal is null ? a.SequenceEqual(b) : a.Zip(b).All(p => equal(p.First, p.Second)));
    private static bool SameFigure(ClientFigure a, ClientFigure b) => a with { Points = b.Points } == b && a.Points.SequenceEqual(b.Points);
    private static string Label(IReadOnlyList<SettingOption> options, string value) => options.FirstOrDefault(o => o.Value == value)?.Label ?? value;

    private Task PatchAsync(RoomPatch patch) => Change((api, client, ct) => api.PatchRoomAsync(client, patch, ct));
    // A value moved on a slider or with arrows goes a moment after the last move (SendDelay); the room's snapshots
    // leave it alone meanwhile.
    public TimeSpan SendDelay { get; set; } = TimeSpan.FromMilliseconds(600);
    private readonly Dictionary<string, (IDisposable Timer, Func<Task> Send)> _sends = [];
    private readonly Dictionary<string, long> _heldUntil = [];
    // A switch or choice just tapped goes at once and is held as a slider's value is, until show may set it again: a
    // moment (after) once it was taken, at once when it was refused.
    private readonly Dictionary<string, object> _choices = [];
    private async Task ChooseAsync(string key, Func<MultiroomClient, string, CancellationToken, Task> send, Action show, TimeSpan after)
    {
        var choice = _choices[key] = new object();
        var taken = false;
        try { await Change(async (api, client, ct) => { await send(api, client, ct); taken = true; }); }
        finally
        {
            if (taken && after > TimeSpan.Zero) await Task.Delay(after);
            // Not after a newer choice of the same, nor with another client's page open.
            if (_choices.GetValueOrDefault(key) == choice) { _choices.Remove(key); show(); }
        }
    }
    // The client reports most of these itself, some time after the server answered.
    private void Choose(string key, RoomPatch patch) =>
        _ = ChooseAsync(key, (api, client, ct) => api.PatchRoomAsync(client, patch, ct), () => Apply(Row, _room), LatestValue.Hold + TimeSpan.FromSeconds(1));
    // Waiting to go, and a moment after it went: snapshots read before the server took the value carry the old one.
    private bool Pending(string key) => _choices.ContainsKey(key) || _sends.ContainsKey(key) || _heldUntil.TryGetValue(key, out var until) && Environment.TickCount64 < until;
    // Any of a kind (the gestures of the buttons, each sent on its own).
    private bool PendingAny(string prefix) => _sends.Keys.Concat(_heldUntil.Keys).Any(k => k.StartsWith(prefix, StringComparison.Ordinal) && Pending(k));
    private void SendPatchSoon(string key, RoomPatch patch) => SendSoon(key, () => PatchAsync(patch));
    private void SendSoon(string key, Func<Task> send)
    {
        if (SendDelay <= TimeSpan.Zero) { _ = send(); return; }
        _heldUntil[key] = Environment.TickCount64 + (long)(SendDelay + LatestValue.Hold + TimeSpan.FromSeconds(1)).TotalMilliseconds;
        if (_sends.Remove(key, out var waiting)) waiting.Timer.Dispose();
        _sends[key] = (Avalonia.Threading.DispatcherTimer.RunOnce(() => { _sends.Remove(key); _ = send(); }, SendDelay), send);
    }
    private EqualizerViewModel? _eq;
    public EqualizerViewModel Eq => _eq ??= new(execute, () => Client, read);

    // --- the header ---------------------------------------------------------------------------------------------
    [ObservableProperty] private bool _isRenaming;
    [ObservableProperty] private string _renameText = "";
    [RelayCommand] private void StartRename() { if (!Connected) return; RenameText = Row?.Name ?? ""; IsRenaming = true; }
    [RelayCommand] private void CancelRename() => IsRenaming = false;
    [RelayCommand] private async Task SaveRenameAsync()
    {
        var name = RenameText.Trim();
        IsRenaming = false;
        if (name.Length > 0 && name != Row?.Name) await PatchAsync(new(Name: name));
    }
    [ObservableProperty] private bool _canWake;
    [ObservableProperty] private bool _canForget;
    [ObservableProperty] private bool _confirmForget;
    public string ForgetLabel => Loc.T(ConfirmForget ? "Common.Sure" : "ClientDetail.Forget");
    partial void OnConfirmForgetChanged(bool value) => OnPropertyChanged(nameof(ForgetLabel));
    [RelayCommand] private Task WakeAsync() => Change((api, c, ct) => api.WakeRoomAsync(c, ct));
    [RelayCommand] private async Task ForgetAsync()
    {
        if (!CanForget) return;
        if (!ConfirmForget) { ConfirmForget = true; return; }
        ConfirmForget = false;
        var forgotten = false; var upnp = Row?.IsUpnp == true;
        await Change(async (api, c, ct) => { await (upnp ? api.RemoveUpnpRoomAsync(c, ct) : api.ForgetRoomAsync(c, ct)); forgotten = c == Client; });
        if (forgotten) Closed?.Invoke();
    }
    // The room's own picture: set from a file the view picked, or removed for its art again.
    public Task SetPictureAsync(byte[] image, string contentType) => Change(async (api, c, ct) =>
    {
        await api.SetRoomImageAsync(c, image, contentType, ct);
        if (c == Client && Row?.Room is { } room && Artwork is { } pictures) await room.ReloadPictureAsync(pictures);
    });
    [RelayCommand] private Task RemovePictureAsync() => Change(async (api, c, ct) =>
    {
        await api.RemoveRoomImageAsync(c, ct);
        if (c == Client && Row?.Room is { } room && Artwork is { } pictures) await room.ReloadPictureAsync(pictures);
    });
    public ArtworkCache? Artwork { get; set; }

    // --- Audio --------------------------------------------------------------------------------------------------
    [ObservableProperty] private IReadOnlyList<SettingOption> _audioDevices = [];
    [ObservableProperty] private SettingOption? _selectedAudioDevice;
    [ObservableProperty] private string _audioDeviceNote = "";
    partial void OnSelectedAudioDeviceChanged(SettingOption? value) { if (!_applying && value is not null) Choose("audioDevice", new(AudioDeviceId: value.Value)); }
    // Answered before the client has scanned; the room's next snapshot brings the new list. Running (the spinner over
    // the devices) until the list changes, at most 5 s.
    private string _audioDevicesSeen = "";
    [RelayCommand] private async Task RescanAsync()
    {
        var before = _audioDevicesSeen;
        await Change((api, c, ct) => api.RescanAudioAsync(c, ct));
        for (var i = 0; i < 20 && _audioDevicesSeen == before; i++) await Task.Delay(250);
    }
    // The room's own buffer in 500 ms steps from 1 to 11 s, as the client takes them; it refuses, never clamps, a size it
    // cannot hold, so the value shown is the one it reports.
    [ObservableProperty] private bool _hasBuffer;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(BufferText))] private double _bufferMs;
    public string BufferText => $"{BufferMs / 1000:0.0} s";
    partial void OnBufferMsChanged(double value)
    {
        if (_applying || Client is null) return;
        var ms = (uint)Math.Clamp(Math.Round(value / 500) * 500, 1000, 11000);
        SendPatchSoon("buffer", new(BufferMs: ms));
    }
    [ObservableProperty] private SettingOption? _selectedVolumeControl;
    [ObservableProperty] private string _volumeControlNote = "";
    partial void OnSelectedVolumeControlChanged(SettingOption? value) { if (!_applying && value is not null) Choose("volumeControl", new(VolumeControl: value.Value)); }
    [ObservableProperty] private bool _hasNormalization;
    [ObservableProperty] private bool _normalization;
    partial void OnNormalizationChanged(bool value) { if (!_applying) Choose("normalization", new(Normalization: value)); }
    [ObservableProperty] private bool _hasDriftCorrection;
    [ObservableProperty] private SettingOption? _selectedDriftCorrection;
    [ObservableProperty] private string _driftCorrectionNote = "";
    partial void OnSelectedDriftCorrectionChanged(SettingOption? value)
    {
        if (!_applying && value is not null && Enum.TryParse<DriftCorrection>(value.Value, true, out var mode)) Choose("driftCorrection", new(DriftCorrection: mode));
    }
    [ObservableProperty] private SettingOption? _selectedAudioControl;
    [ObservableProperty] private string _bitPerfectNote = "";
    // Force Bit-Perfect allows no software volume and no normalization.
    [ObservableProperty] private bool _isStrict;
    partial void OnSelectedAudioControlChanged(SettingOption? value)
    {
        if (!_applying && value is not null && Enum.TryParse<AudioControl>(value.Value, true, out var mode)) Choose("audioControl", new(AudioControl: mode));
    }

    // --- Sync & buffer ------------------------------------------------------------------------------------------
    [ObservableProperty] private IReadOnlyList<ClientFigure> _figures = [];
    // The latest rooms.sync entry for the open room (sync, bufferedMs, playback, rejoins), newer than its snapshot,
    // and the samples read since it opened, for the graphs.
    private JsonElement? _live;
    private readonly record struct Sample(double? Drift, double? Offset, double? Applied, double? Buffered, double? ClockTarget);
    private readonly List<Sample> _history = [];
    private const int HistoryLength = 300;
    // The rooms.sync event: every connected room's sync and buffer, once a second.
    public void ApplySync(string data)
    {
        if (Client is null) return;
        try
        {
            using var json = JsonDocument.Parse(data);
            if (ClientRow.Property(json.RootElement, "rooms") is not { ValueKind: JsonValueKind.Array } rooms) return;
            foreach (var room in rooms.EnumerateArray())
                if (ClientRow.Text(room, "client") == Client) { _live = room.Clone(); break; }
        }
        catch (JsonException) { return; }
        if (_live is not { } live) return;
        var sync = ClientRow.Property(live, "sync");
        _history.Add(new(ClientRow.Number(sync, "driftPpm"), ClientRow.Number(sync, "offsetUs"), ClientRow.Number(sync, "appliedPpm"),
            ClientRow.Number(live, "bufferedMs"), ClientRow.Number(sync, "hardwareTargetPpm")));
        if (_history.Count > HistoryLength) _history.RemoveAt(0);
        UpdateFigures();
        UpdateSummaries();
    }
    private void UpdateFigures()
    {
        var a = _room?.Actual;
        if (a?.Connected != true) { Figures = []; return; }
        var sync = ClientRow.Property(_live, "sync") ?? a.Sync;
        var buffered = ClientRow.Number(_live, "bufferedMs") ?? a.BufferedMs;
        var underruns = ClientRow.Number(ClientRow.Property(_live, "playback") ?? a.Playback, "underruns");
        var rejoins = ClientRow.Number(_live, "rejoins") ?? a.Rejoins;
        var uncorrected = a.Plan is { DriftCorrected: false };
        // Corrected through its own clock (MATP section 61): the applied ppm is the trim the client programmed.
        var clock = a.Plan?.DriftActuator == "hardwareClock";
        static string Num(double? value, int digits) => value is { } v ? v.ToString("F" + digits, CultureInfo.CurrentCulture) : "—";
        IReadOnlyList<double> Points(Func<Sample, double?> value) => [.. _history.Select(value).OfType<double>()];
        var applied = ClientRow.Number(sync, "appliedPpm");
        List<ClientFigure> figures =
        [
            new(Loc.T(uncorrected ? "Fig.DriftUncorrected" : "Fig.Drift"), $"{Num(ClientRow.Number(sync, "driftPpm"), 1)} ppm", Points(x => x.Drift)),
            new(Loc.T("Fig.Offset"), $"{Num(ClientRow.Number(sync, "offsetUs"), 0)} µs", Points(x => x.Offset)),
            clock ? new(Loc.T("Fig.HardwareClock"), $"{(applied > 0 ? "+" : "")}{Num(applied, 0)} ppm", Points(x => x.Applied))
                : new(Loc.T(uncorrected ? "Fig.AppliedUncorrected" : "Fig.Applied"), $"{Num(applied, 1)} ppm", Points(x => x.Applied), uncorrected),
        ];
        if (clock) figures.Add(new(Loc.T("Fig.ClockTarget"), $"{Num(ClientRow.Number(sync, "hardwareTargetPpm"), 1)} ppm", Points(x => x.ClockTarget)));
        figures.Add(new(Loc.T("Fig.Buffer"), buffered is { } ms ? a.BufferMs is { } size ? Loc.T("Fig.BufferOf", Num(ms / 1000.0, 1), Num(size / 1000.0, 1)) : $"{Num(ms / 1000.0, 1)} s" : "—",
            Points(x => x.Buffered)));
        figures.Add(new(Loc.T("Fig.Underruns"), $"{Num(underruns, 0)} / {Num(rejoins, 0)}", []));
        if (!Same(figures, Figures, SameFigure)) Figures = figures;
    }
    // The room's ceiling in whole dB (-60 to 0) and the device's output latency in ms, sent a moment after the last move.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MaxVolumeText))] private double _maxVolumeDb;
    public string MaxVolumeText => $"{MaxVolumeDb:0} dB";
    [RelayCommand] private void MaxVolumeStep(string step) => MaxVolumeDb = Math.Clamp(Math.Round(MaxVolumeDb) + int.Parse(step, CultureInfo.InvariantCulture), -60, 0);
    partial void OnMaxVolumeDbChanged(double value) { if (!_applying && Client is not null) SendPatchSoon("maxVolume", new(MaxVolumeDb: Math.Clamp(Math.Round(value), -60, 0))); }
    // A slider for the rough value, - and + for single milliseconds.
    public const double MaxLatencyMs = 500;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LatencyText))] private double _outputLatencyMs;
    public string LatencyText => $"{OutputLatencyMs:0} ms";
    partial void OnOutputLatencyMsChanged(double value)
    {
        if (!_applying && Client is not null) SendPatchSoon("latency", new(OutputLatencyMs: (ulong)Math.Clamp(Math.Round(value), 0, MaxLatencyMs)));
    }
    [RelayCommand] private void LatencyStep(string step) => OutputLatencyMs = Math.Clamp(Math.Round(OutputLatencyMs) + int.Parse(step, CultureInfo.InvariantCulture), 0, MaxLatencyMs);

    // --- Device -------------------------------------------------------------------------------------------------
    private readonly Dictionary<string, JsonElement> _device = [];
    [ObservableProperty] private bool _isDeviceLoading;
    [ObservableProperty] private string _deviceNote = "";
    public bool HasEthernet => ClientRow.Flag(DeviceOf("network"), "supported") == true;
    public bool HasLeds => ClientRow.Flag(DeviceOf("leds"), "supported") == true;
    public bool HasBluetooth => ClientRow.Text(DeviceOf("bluetooth"), "quality") is not null;
    public bool BluetoothBusy => ClientRow.Flag(DeviceOf("bluetooth"), "busy") == true;
    public bool HasPower => ClientRow.Flag(DeviceOf("power"), "supported") == true;
    public bool HasDeepSleep => ClientRow.Flag(DeviceOf("power"), "deepSleep") == true;
    public string PowerState => ClientRow.PowerLabel(ClientRow.Text(DeviceOf("power"), "state") ?? "unknown");
    [ObservableProperty] private SettingOption? _selectedEthernet;
    [ObservableProperty] private bool _ledsOn;
    [ObservableProperty] private SettingOption? _selectedBluetooth;
    // The idle delays as positions on IdleMinutes (a stepped slider each), sent together a moment after the last move.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StandbyText))] private double _standbyStep;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DeepSleepText))] private double _deepSleepStep;
    public string StandbyText => IdleLabel(StandbyStep);
    public string DeepSleepText => IdleLabel(DeepSleepStep);
    private static int IdleAt(double step) => IdleMinutes[Math.Clamp((int)Math.Round(step), 0, IdleMinutes.Count - 1)];
    private static string IdleLabel(double step) => IdleAt(step) switch { 0 => Loc.T("Common.Off"), var m and >= 60 when m % 60 == 0 => $"{m / 60} h", var m and > 60 => $"{m / 60.0:0.#} h", var m => $"{m} min" };
    // The step nearest to what the device reports.
    private static double StepOf(double? seconds) =>
        IdleMinutes.Select((m, i) => (Distance: Math.Abs(m - (seconds ?? 0) / 60), Index: i)).MinBy(x => x.Distance).Index;
    private readonly Dictionary<string, string> _deviceErrors = [];
    private JsonElement? DeviceOf(string key) => _device.TryGetValue(key, out var value) ? value : null;

    // Each read on its own: a device without Bluetooth refuses that one.
    public Task LoadDeviceAsync() => ReadAsync(async (api, client, ct) =>
    {
        IsDeviceLoading = true;
        try
        {
            foreach (var key in new[] { "network", "leds", "power", "bluetooth" })
                try
                {
                    var answer = (await api.RoomDeviceAsync(client, key, ct)).Clone();
                    if (client != Client) return;
                    _device[key] = answer; _deviceErrors.Remove(key);
                }
                catch (ApiException e) { if (client != Client) return; _device.Remove(key); _deviceErrors[key] = e.Message; }
        }
        finally { IsDeviceLoading = false; DeviceChanged(); }
    });
    private void DeviceChanged()
    {
        _applying = true;
        try
        {
            if (!Pending("ethernet")) SelectedEthernet = EthernetSpeeds.FirstOrDefault(o => ClientRow.Property(ClientRow.Property(ClientRow.Property(DeviceOf("network"), "network"), "ethernet"), "speedMbps") is { } speed
                && speed.ToString() == o.Value);
            if (!Pending("leds")) LedsOn = ClientRow.Flag(DeviceOf("leds"), "off") != true;
            if (!Pending("bluetooth")) SelectedBluetooth = BluetoothQualities.FirstOrDefault(o => o.Value == ClientRow.Text(DeviceOf("bluetooth"), "quality"));
            if (!Pending("power"))
            {
                StandbyStep = StepOf(ClientRow.Number(DeviceOf("power"), "standbyAfterSeconds"));
                DeepSleepStep = StepOf(ClientRow.Number(DeviceOf("power"), "deepSleepAfterSeconds"));
            }
        }
        finally { _applying = false; }
        DeviceNote = string.Join("\n", new[] { "network", "leds", "power" }.Select(k => _deviceErrors.GetValueOrDefault(k)).Where(e => !string.IsNullOrEmpty(e)));
        foreach (var property in new[] { nameof(HasEthernet), nameof(HasLeds), nameof(HasBluetooth), nameof(BluetoothBusy), nameof(HasPower), nameof(HasDeepSleep),
            nameof(PowerState) }) OnPropertyChanged(property);
        UpdateSummaries();
    }
    private Task ChangeDeviceAsync(string key, object body) => Change((api, client, ct) => PatchDeviceAsync(api, client, key, body, ct));
    private async Task PatchDeviceAsync(MultiroomClient api, string client, string key, object body, CancellationToken ct)
    {
        var answer = await api.PatchRoomDeviceAsync(client, key, body, ct);
        if (client != Client) return;
        if (answer is { } now) _device[key] = now.Clone();
        DeviceChanged();
    }
    // Its answer carries the new value; until then another setting's answer leaves this one alone.
    private void ChooseDevice(string choice, string key, object body) =>
        _ = ChooseAsync(choice, (api, client, ct) => PatchDeviceAsync(api, client, key, body, ct), DeviceChanged, TimeSpan.Zero);
    partial void OnSelectedEthernetChanged(SettingOption? value) { if (!_applying && value is not null) ChooseDevice("ethernet", "network", new { speedMbps = value.Value }); }
    partial void OnLedsOnChanged(bool value) { if (!_applying) ChooseDevice("leds", "leds", new { off = !value }); }
    partial void OnSelectedBluetoothChanged(SettingOption? value) { if (!_applying && value is not null) ChooseDevice("bluetooth", "bluetooth", new { quality = value.Value }); }
    // Idle delays in minutes here, seconds on the client.
    partial void OnStandbyStepChanged(double value) => SendPowerSoon();
    partial void OnDeepSleepStepChanged(double value) => SendPowerSoon();
    private void SendPowerSoon()
    {
        if (_applying || Client is null) return;
        uint standby = (uint)IdleAt(StandbyStep) * 60, deep = (uint)IdleAt(DeepSleepStep) * 60;
        SendSoon("power", () => ChangeDeviceAsync("power", HasDeepSleep
            ? new { standbyAfterSeconds = standby, deepSleepAfterSeconds = deep } : new { standbyAfterSeconds = standby }));
    }
    [RelayCommand] private Task PowerAsync(string action) => Change(async (api, client, ct) =>
    {
        await api.RoomPowerAsync(client, action, ct);
        JsonElement? power = null;
        try { power = (await api.RoomDeviceAsync(client, "power", ct)).Clone(); } catch (ApiException) { }
        if (client != Client) return;
        if (power is { } now) _device["power"] = now;
        DeviceChanged();
    });
    // --- Listening ----------------------------------------------------------------------------------------------
    // Who listens in the room (their likes, plays and book positions); "" is the household.
    [ObservableProperty] private IReadOnlyList<SettingOption> _listeners = [];
    [ObservableProperty] private string _listener = "";
    [ObservableProperty] private SettingOption? _selectedListener;
    private static string ListenerLabel(string name) => name.Length == 0 ? Loc.T("ClientDetail.Household") : name;
    private Task LoadListenersAsync() => _read(async (api, ct) =>
    {
        var names = await api.UserNamesAsync(ct);
        _applying = true;
        try
        {
            Listeners = [.. new[] { "" }.Concat(names).Append(Listener).Distinct().Select(n => new SettingOption(n, ListenerLabel(n)))];
            SelectedListener = Listeners.First(o => o.Value == Listener);
        }
        finally { _applying = false; }
    });
    partial void OnSelectedListenerChanged(SettingOption? value)
    {
        if (_applying || value is null || value.Value == Listener) return;
        Listener = value.Value;
        Choose("listener", new(User: value.Value));
    }

    // --- Capabilities and Diagnostics: read only ----------------------------------------------------------------
    // Capabilities: the same features and the same format grid for every client, each marked where it has it.
    [ObservableProperty] private IReadOnlyList<ClientFeature> _features = [];
    [ObservableProperty] private IReadOnlyList<FormatRow> _formatRows = [];
    [ObservableProperty] private string _formatNote = "";
    public static IReadOnlyList<SettingOption> SampleTypes { get; } =
        [new("int16", "ClientDetail.Bit16"), new("int24", "ClientDetail.Bit24"), new("int24in32", "ClientDetail.Bit24in32"), new("int32", "ClientDetail.Bit32"), new("float32", "ClientDetail.SampleFloat")];
    private static readonly int[] Rates = [44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000];
    private void ApplyCapabilities(RoomActual? a)
    {
        var caps = a?.Capabilities is { ValueKind: JsonValueKind.Object } c ? c : (JsonElement?)null;
        var hv = ClientRow.Property(caps, "hardwareVolume");
        var hc = ClientRow.Property(caps, "hardwareClock");
        var access = ClientRow.Text(caps, "accessMode");
        string Db(double? v) => v is { } d ? d.ToString("0.#", CultureInfo.CurrentCulture) : "?";
        IReadOnlyList<ClientFeature> features =
        [
            new(Loc.T("Cap.HardwareVolume"), caps is null ? Loc.T("Cap.NotReported") : ClientRow.Flag(hv, "available") != true ? Loc.T("Cap.SoftwareVolume") :
                string.Join(" · ", new[] { ClientRow.Text(hv, "control"),
                    ClientRow.Number(hv, "minDb") is { } min ? $"{Db(min)} … {Db(ClientRow.Number(hv, "maxDb"))} dB" : null,
                    ClientRow.Number(hv, "steps") is { } steps ? Loc.T("Cap.Steps", steps.ToString("0", CultureInfo.CurrentCulture)) : null,
                    ClientRow.Flag(hv, "hasMute") == true ? Loc.T("Cap.Mute") : null }.Where(t => t is not null)),
                ClientRow.Flag(hv, "available") == true),
            new(Loc.T("Cap.HardwareDrift"), caps is null ? Loc.T("Cap.NotReported") : ClientRow.Flag(hc, "available") != true
                    ? Loc.T("Cap.DriftResampled") : Loc.T("Cap.ClockTrimmed") +
                    (ClientRow.Number(hc, "minPpm") is { } lo ? $" · {Db(lo)} … {Db(ClientRow.Number(hc, "maxPpm"))} ppm" : ""),
                ClientRow.Flag(hc, "available") == true),
            new(Loc.T("Cap.Exclusive"), access is null ? Loc.T("Cap.NotReported") : access == "exclusive"
                    ? Loc.T("Cap.ExclusiveYes") : Loc.T("Cap.Shared"), access == "exclusive"),
        ];
        if (!Same(features, Features)) Features = features;
        var formats = ClientRow.Property(caps, "formats") is { ValueKind: JsonValueKind.Array } list
            ? list.EnumerateArray().Select(f => (Rate: (int)(ClientRow.Number(f, "sampleRate") ?? 0), Type: ClientRow.Text(f, "sampleType") ?? "",
                Channels: (int)(ClientRow.Number(f, "channels") ?? 0))).ToArray() : [];
        var preferred = ClientRow.Number(caps, "preferredSampleRate");
        IReadOnlyList<FormatRow> formatRows = [.. Rates.Union(formats.Select(f => f.Rate)).Where(r => r > 0).Order().Select(rate => new FormatRow(
            $"{rate / 1000.0:0.##} kHz", rate == preferred,
            [.. SampleTypes.Select(t => formats.Any(f => f.Rate == rate && f.Type == t.Value))]))];
        if (!Same(formatRows, FormatRows, (x, y) => x with { Types = y.Types } == y && x.Types.SequenceEqual(y.Types))) FormatRows = formatRows;
        var channels = formats.Select(f => f.Channels).Where(n => n > 0).Distinct().Order().ToArray();
        FormatNote = formats.Length == 0 ? Loc.T("Cap.NoFormats")
            : Loc.T("Cap.Formats", formats.Length) + (channels.Length > 0 ? $" · {string.Join(", ", channels.Select(n => n switch { 1 => Loc.T("Cap.Mono"), 2 => Loc.T("Cap.Stereo"), _ => Loc.T("Cap.Channels", n) }))}" : "")
            + (preferred is { } p ? Loc.T("Cap.Preferred", (p / 1000.0).ToString("0.##", CultureInfo.CurrentCulture)) : "");
    }
    private static string Format(JsonElement f) => f.ValueKind != JsonValueKind.Object ? "—"
        : string.Join(" ", new[] { ClientRow.Number(f, "sampleRate") is { } rate ? $"{rate / 1000:0.###} kHz" : null,
            ClientRow.Text(f, "sampleType") is { } type ? SampleTypes.FirstOrDefault(t => t.Value == type)?.Label ?? type : null,
            ClientRow.Number(f, "channels") is { } ch ? $"{ch} ch" : null }.Where(t => t is not null));
    // --- Diagnostics: the device's figures live (system.metrics, once a second, with a graph each), the device, the
    // playback plan and the settings as wanted, sent and kept by the core ---------------------------------------
    [ObservableProperty] private IReadOnlyList<ClientFigure> _systemFigures = [];
    [ObservableProperty] private IReadOnlyList<ClientFact> _deviceFacts = [];
    [ObservableProperty] private IReadOnlyList<ClientFact> _playbackFacts = [];
    [ObservableProperty] private IReadOnlyList<SettingRow> _settingRows = [];
    private JsonElement? _liveSystem;
    private readonly record struct SystemSample(double? Cpu, double? Memory, double? Temperature);
    private readonly List<SystemSample> _systemHistory = [];
    // The system.metrics event: this server's, the core's and every room's figures.
    public void ApplySystem(string data)
    {
        if (Client is null) return;
        try
        {
            using var json = JsonDocument.Parse(data);
            if (ClientRow.Property(json.RootElement, "rooms") is not { ValueKind: JsonValueKind.Array } rooms) return;
            foreach (var room in rooms.EnumerateArray())
                if (ClientRow.Text(room, "client") == Client && ClientRow.Property(room, "metrics") is { ValueKind: JsonValueKind.Object } metrics)
                { _liveSystem = metrics.Clone(); break; }
        }
        catch (JsonException) { return; }
        if (_liveSystem is not { } m) return;
        _systemHistory.Add(new(ClientRow.Number(m, "systemCpuPercent") ?? ClientRow.Number(m, "cpuPercent"), MemoryPercent(m), ClientRow.Number(m, "temperatureC")));
        if (_systemHistory.Count > HistoryLength) _systemHistory.RemoveAt(0);
        UpdateDiagnostics();
        UpdateSummaries();
    }
    private static double? MemoryPercent(JsonElement? m) =>
        ClientRow.Number(m, "systemMemoryTotalBytes") is > 0 and var total && ClientRow.Number(m, "systemMemoryAvailableBytes") is { } free
            ? 100 * (1 - Math.Min(free, total) / total) : null;
    private static string Bytes(double? bytes) => bytes switch
    {
        null => "—",
        >= 1L << 30 => $"{bytes / (1L << 30):0.0} GB",
        >= 100L << 20 => $"{bytes / (1L << 20):0} MB",
        _ => $"{bytes / (1L << 20):0.0} MB",
    };
    private static string Duration(double? ms)
    {
        if (ms is not { } value) return "—";
        var t = TimeSpan.FromMilliseconds(value);
        return t.TotalDays >= 1 ? $"{(int)t.TotalDays} d {t.Hours} h" : t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : $"{t.Minutes} min";
    }
    private string DiagnosticsSummary()
    {
        var m = _liveSystem ?? _room?.Actual?.System;
        var cpu = ClientRow.Number(m, "systemCpuPercent") ?? ClientRow.Number(m, "cpuPercent");
        var memory = MemoryPercent(m);
        return cpu is null && memory is null ? Loc.T("Diag.Summary")
            : string.Join(" · ", new[] { cpu is { } c ? $"CPU {c:0} %" : null, memory is { } r ? $"RAM {r:0} %" : null,
                ClientRow.Number(m, "temperatureC") is { } t ? $"{t:0} °C" : null }.Where(x => x is not null));
    }
    private void UpdateDiagnostics()
    {
        var r = _room; var a = r?.Actual; var d = r?.Desired; var s = a?.Settings;
        var m = _liveSystem ?? a?.System;
        IReadOnlyList<double> Points(Func<SystemSample, double?> value) => [.. _systemHistory.Select(value).OfType<double>()];
        List<ClientFigure> figures = [];
        if ((ClientRow.Number(m, "systemCpuPercent") ?? ClientRow.Number(m, "cpuPercent")) is { } cpu)
            figures.Add(new("CPU", $"{cpu:0.0} %", Points(x => x.Cpu), Detail: ClientRow.Number(m, "cpuPercent") is { } own && ClientRow.Number(m, "systemCpuPercent") is not null
                ? Loc.T("Diag.Galdrun", $"{own:0.0} %") : null));
        if (MemoryPercent(m) is { } memory)
            figures.Add(new(Loc.T("Diag.Memory"), $"{memory:0} %", Points(x => x.Memory), Detail:
                Loc.T("Diag.Of", Bytes(ClientRow.Number(m, "systemMemoryTotalBytes") - ClientRow.Number(m, "systemMemoryAvailableBytes")), Bytes(ClientRow.Number(m, "systemMemoryTotalBytes")))
                + (ClientRow.Number(m, "memoryBytes") is { } mine ? " · " + Loc.T("Diag.Galdrun", Bytes(mine)) : "")));
        if (ClientRow.Number(m, "temperatureC") is { } temperature)
            figures.Add(new(Loc.T("Diag.ChipTemperature"), $"{temperature:0} °C", Points(x => x.Temperature), Detail: Loc.T("Diag.Sensor")));
        if (ClientRow.Number(m, "cpuMhz") is { } mhz) figures.Add(new(Loc.T("Diag.Clock"), $"{mhz:0} MHz", [], Detail: ClientRow.Number(m, "cpuCores") is { } cores ? cores == 1 ? Loc.T("Diag.OneCore") : Loc.T("Diag.Cores", cores.ToString("0", CultureInfo.CurrentCulture)) : null));
        foreach (var (label, total, free) in new[] { (Loc.T("Diag.InternalRam"), "internalMemoryTotalBytes", "internalMemoryAvailableBytes"), ("PSRAM", "psramTotalBytes", "psramAvailableBytes") })
            if (ClientRow.Number(m, total) is > 0 and var t && ClientRow.Number(m, free) is { } f)
                figures.Add(new(label, $"{100 * (1 - f / t):0} %", [], Detail: Loc.T("Diag.Of", Bytes(t - f), Bytes(t))));
        if (!Same(figures, SystemFigures, SameFigure)) SystemFigures = figures;

        var wifi = ClientRow.Text(m, "networkLink") == "wifi";
        IReadOnlyList<ClientFact> deviceFacts = [.. new ClientFact?[]
        {
            ClientRow.Text(m, "machineModel") is { } model ? new(Loc.T("Diag.Device"), model) : null,
            ClientRow.Text(m, "cpuModel") is { } cpuModel ? new(Loc.T("Diag.Processor"), cpuModel + (ClientRow.Text(m, "cpuArchitecture") is { } arch ? $" ({arch})" : "")) : null,
            ClientRow.Number(m, "uptimeMs") is { } up ? new(Loc.T("Diag.GaldrunRunning"), Duration(up)) : null,
            ClientRow.Number(m, "systemUptimeMs") is { } sysUp ? new(Loc.T("Diag.SystemRunning"), Duration(sysUp)) : null,
            ClientRow.Number(m, "threads") is { } threads ? new(Loc.T("Diag.Threads"), $"{threads:0}" + (ClientRow.Number(m, "handles") is { } h ? Loc.T("Diag.Handles", h.ToString("0", CultureInfo.CurrentCulture)) : "")) : null,
            ClientRow.Text(m, "networkLink") is { } link ? new(Loc.T("Diag.Network"), !wifi ? "Ethernet" : string.Join(" · ", new[] { "WLAN",
                ClientRow.Number(m, "wifiRssiDbm") is { } dbm ? $"{dbm:0} dBm" : null, ClientRow.Number(m, "wifiChannel") is { } ch ? Loc.T("Diag.Channel", ch.ToString("0", CultureInfo.CurrentCulture)) : null,
                ClientRow.Number(m, "wifiRxRateKbps") is { } kbps ? $"{kbps / 1000:0} Mbps" : null }.Where(x => x is not null)), wifi && ClientRow.Number(m, "wifiRssiDbm") is < -75) : null,
        }.OfType<ClientFact>()];
        if (!Same(deviceFacts, DeviceFacts)) DeviceFacts = deviceFacts;

        var health = ClientRow.Property(_live, "health") ?? a?.Health;
        var healthState = ClientRow.Text(health, "state");
        var sync = ClientRow.Property(_live, "sync") ?? a?.Sync;
        var buffered = ClientRow.Number(_live, "bufferedMs") ?? a?.BufferedMs;
        IReadOnlyList<ClientFact> playbackFacts = a is null ? [] : [.. new ClientFact?[]
        {
            new(Loc.T("Diag.State"), !a.Connected ? Loc.T("Diag.NotConnected") : a.NotReadyReason is { } why ? Loc.T("ClientDetail.NotReady", why) : Loc.T("Diag.Ready"), !a.Connected || a.NotReadyReason is not null),
            healthState is { } state ? new(Loc.T("Diag.Health"), state == "ok" ? "OK" : $"{state}" + (ClientRow.Number(health, "rejoins") is > 0 and var rj ? Loc.T("Diag.Rejoins", rj.ToString("0", CultureInfo.CurrentCulture)) : "")
                + (ClientRow.Number(health, "recentUnderruns") is > 0 and var u ? Loc.T("Diag.Underruns", u.ToString("0", CultureInfo.CurrentCulture)) : ""), state != "ok") : null,
            a.Plan is { } plan ? new(Loc.T("Diag.Plan"), plan.Reason) : null,
            a.Plan is { } p1 ? new(Loc.T("Diag.Output"), Format(p1.OutputFormat)) : null,
            a.Plan?.SourceFormat is { } source ? new(Loc.T("Diag.Source"), Format(source)) : null,
            a.Plan is { } p2 ? new(Loc.T("Diag.Drift"), Loc.T(p2.DriftCorrected ? p2.DriftActuator == "hardwareClock" ? "Diag.CorrectedClock" : "Diag.CorrectedResampling" : "Diag.NotCorrected")) : null,
            d?.Grouped == true ? new(Loc.T("Diag.Zone"), Loc.T("Diag.Shared")) : null,
            buffered is { } ms ? new(Loc.T("Diag.Buffered"), a.BufferMs is { } size ? Loc.T("Fig.BufferOf", $"{ms / 1000:0.0}", $"{size / 1000.0:0.0}") : $"{ms / 1000:0.0} s") : null,
            ClientRow.Number(sync, "offsetUs") is { } offset ? new(Loc.T("Diag.Offset"), $"{offset:0} µs") : null,
            a.StartDetail is { } start ? new(Loc.T("Diag.Start"), start) : null,
        }.OfType<ClientFact>()];
        if (!Same(playbackFacts, PlaybackFacts)) PlaybackFacts = playbackFacts;

        string V(object? v) => v switch { null => "—", bool b => Loc.T(b ? "Common.Yes" : "Common.No"), double x => x.ToString("0.##", CultureInfo.CurrentCulture), _ => Convert.ToString(v, CultureInfo.CurrentCulture) ?? "—" };
        string Pct(double? v) => v is { } x ? $"{x * 100:0} %" : "—";
        SettingRow Row(string name, string want, string sent, string core) => new(name, want, sent, core, core != "—" && sent != "—" && core != sent);
        IReadOnlyList<SettingRow> settingRows = d is null ? [] :
        [
            Row(Loc.T("Row.AudioControl"), V(d.AudioControl), V(d.AudioControl), V(ClientRow.Text(s, "audioControl"))),
            Row(Loc.T("Row.Volume"), Pct(d.Volume), Pct(d.EffectiveVolume), Pct(ClientRow.Number(s, "volume"))),
            Row(Loc.T("Row.Muted"), V(d.Muted), V(d.EffectiveMuted), V(ClientRow.Flag(s, "muted"))),
            Row(Loc.T("Row.OutputLatency"), d.OutputLatencyMs is { } l ? $"{l} ms" : "—", d.OutputLatencyMs is { } l2 ? $"{l2} ms" : "—",
                ClientRow.Number(s, "outputLatencyMs") is { } l3 ? $"{l3:0} ms" : "—"),
            // None set is the full volume, 0 dB; the core keeps no copy of it.
            Row(Loc.T("Row.MaxVolume"), $"{d.MaxVolumeDb ?? 0:0} dB", $"{d.MaxVolumeDb ?? 0:0} dB", "—"),
        ];
        if (!Same(settingRows, SettingRows)) SettingRows = settingRows;
    }
}
