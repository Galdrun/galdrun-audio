using System.Globalization;
using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// One band of a room's equalizer (server-gui eqEditor): a peak, shelf or pass filter at a frequency with its Q and,
// where it has one, its gain.
public sealed partial class EqBand(Action changed) : ObservableObject
{
    public static IReadOnlyList<SettingOption> Types { get; } =
        [new("peak", "Eq.Peak"), new("lowShelf", "Eq.LowShelf"), new("highShelf", "Eq.HighShelf"), new("highPass", "Eq.HighPass"), new("lowPass", "Eq.LowPass")];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(UsesGain))] private SettingOption _type = Types[0];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FrequencyLabel))] private double _frequencyHz;
    [ObservableProperty] private double _q;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(GainLabel))] private double _gainDb;
    public bool UsesGain => Type.Value is not ("highPass" or "lowPass");
    public string FrequencyLabel => FrequencyHz >= 1000 ? $"{FrequencyHz / 1000:0.#}k" : $"{FrequencyHz:0}";
    public string GainLabel => $"{(GainDb > 0 ? "+" : "")}{GainDb:0.#}";
    internal bool Loading { get; set; }
    partial void OnTypeChanged(SettingOption value) { if (!Loading) changed(); }
    partial void OnFrequencyHzChanged(double value) { if (!Loading) changed(); }
    partial void OnQChanged(double value) { if (!Loading) changed(); }
    partial void OnGainDbChanged(double value) { if (!Loading) changed(); }
    internal object ToJson() => UsesGain
        ? new { type = Type.Value, frequencyHz = FrequencyHz, q = Q, gainDb = GainDb }
        : new { type = Type.Value, frequencyHz = FrequencyHz, q = Q, gainDb = 0.0 };
}

// A room's equalizer, as the web interface's: on or off, a profile copied in, Basic (ten bands an octave apart) or
// Advanced (up to 20 parametric bands), the preamp (set for headroom by itself while AutoPreamp), the response, reset
// and saving as a profile. Every change sends the whole equalizer, a moment after the last (SendDelay), and the
// room's next snapshots do not move what is still being sent.
public sealed partial class EqualizerViewModel(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute, Func<string?> client,
    Func<Func<MultiroomClient, CancellationToken, Task>, Task>? read = null) : ObservableObject
{
    // Its texts read again in another language (the shell, on a change).
    internal void Relocalize() => OnPropertyChanged(string.Empty);
    private static readonly double[] BasicHz = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];
    private const double BasicQ = 1.41;
    public const int MaxBands = 20;
    public TimeSpan SendDelay { get; set; } = TimeSpan.FromMilliseconds(500);
    private bool _loading;
    private IDisposable? _sendTimer;
    private DateTime _quietUntil;
    private string? _loadedFor;

    public ObservableCollection<EqBand> Bands { get; } = [];
    [ObservableProperty] private bool _enabled;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PreampText))] private double _preampDb;
    [ObservableProperty] private bool _autoPreamp = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowBasic), nameof(ShowOther))] private bool _isAdvanced;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowBasic), nameof(ShowOther))] private bool _isBasicLayout = true;
    public bool ShowBasic => !IsAdvanced && IsBasicLayout;
    public bool ShowOther => !IsAdvanced && !IsBasicLayout;
    public string PreampText => $"{PreampDb:0.0} dB";
    [ObservableProperty] private IReadOnlyList<double> _response = [];
    [ObservableProperty] private string _peakText = "";
    [ObservableProperty] private bool _mayClip;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private IReadOnlyList<SettingOption> _profiles = [];
    [ObservableProperty] private SettingOption? _selectedProfile;
    [ObservableProperty] private string _profileName = "";
    public bool CanAddBand => Bands.Count < MaxBands;

    // The room's equalizer as the server has it, unless one sent from here is still on its way.
    public void Apply(JsonElement? eq, RoomPlan? plan, string room)
    {
        Status = StatusOf(Enabled, plan);
        if (DateTime.UtcNow < _quietUntil || _sendTimer is not null) return;
        // The same equalizer as last applied: nothing to set or draw again (snapshots come several times a second
        // while the room's volume is dragged).
        var seen = $"{room}\n{eq?.GetRawText()}";
        if (seen == _seen) return;
        _seen = seen;
        _loading = true;
        try
        {
            Enabled = ClientRow.Flag(eq, "enabled") == true;
            PreampDb = ClientRow.Number(eq, "preampDb") ?? 0;
            var bands = ClientRow.Property(eq, "bands") is { ValueKind: JsonValueKind.Array } list && list.GetArrayLength() > 0
                ? list.EnumerateArray().Select(b => (ClientRow.Text(b, "type") ?? "peak", ClientRow.Number(b, "frequencyHz") ?? 1000,
                    ClientRow.Number(b, "q") ?? 1, ClientRow.Number(b, "gainDb") ?? 0)).ToArray()
                : BasicHz.Select(hz => ("peak", hz, BasicQ, 0.0)).ToArray();
            SetBands(bands);
            IsBasicLayout = IsBasic();
            if (_loadedFor != room) { _loadedFor = room; IsAdvanced = !IsBasicLayout; }
        }
        finally { _loading = false; }
        Status = StatusOf(Enabled, plan);
        Update();
    }
    private void SetBands(IReadOnlyList<(string Type, double Hz, double Q, double Gain)> bands)
    {
        if (Bands.Count != bands.Count)
        {
            Bands.Clear();
            foreach (var _ in bands) Bands.Add(new EqBand(BandChanged));
        }
        for (var i = 0; i < bands.Count; i++)
        {
            var band = Bands[i]; band.Loading = true;
            band.Type = EqBand.Types.FirstOrDefault(t => t.Value == bands[i].Type) ?? EqBand.Types[0];
            band.FrequencyHz = bands[i].Hz; band.Q = bands[i].Q; band.GainDb = bands[i].Gain;
            band.Loading = false;
        }
        OnPropertyChanged(nameof(CanAddBand));
    }
    private bool IsBasic() => Bands.Count == BasicHz.Length && Bands.Select((b, i) => b.Type.Value == "peak" && b.FrequencyHz == BasicHz[i] && Math.Abs(b.Q - BasicQ) < 1e-9).All(x => x);
    private static string StatusOf(bool enabled, RoomPlan? plan)
    {
        if (!enabled) return Loc.T("Eq.Off");
        var core = plan?.Equalizer;
        var clipped = ClientRow.Number(core, "clippedSamples") is > 0 and var n ? Loc.T("Eq.Clipped", n.ToString("0", CultureInfo.CurrentCulture)) : "";
        return ClientRow.Flag(core, "active") == true ? Loc.T("Eq.Active") + clipped
            : plan?.BitPerfect == true ? Loc.T("Eq.BitPerfect")
            : plan is null ? Loc.T("Eq.NotPlaying") : Loc.T("Eq.NotActive") + clipped;
    }

    // The response 20 Hz – 20 kHz, the peak with the preamp, and the preamp itself while automatic.
    private void Update(bool bandsChanged = false)
    {
        var bands = Bands.ToArray();
        Response = [.. Enumerable.Range(0, 121).Select(i => BandsDb(bands, 20 * Math.Pow(1000, i / 120.0)))];
        var peak = Enumerable.Range(0, 241).Max(i => BandsDb(bands, 20 * Math.Pow(1000, i / 240.0)));
        if (AutoPreamp && bandsChanged) { _loading = true; PreampDb = Math.Max(-30, -Math.Ceiling(Math.Max(0, peak) * 10) / 10) + 0.0; _loading = false; }
        var loudest = peak + PreampDb;
        MayClip = loudest > 0.05;
        PeakText = Loc.T("Eq.PeakLevel", $"{(loudest > 0 ? "+" : "")}{loudest:0.0}") + (MayClip ? Loc.T("Eq.MayClip") : "");
        IsBasicLayout = IsBasic();
    }
    // While AutoPreamp, a change of the bands (or switching it on) sets the preamp for their headroom.
    private void BandChanged() { if (!_loading) Changed(bandsChanged: true); }
    partial void OnEnabledChanged(bool value) { if (!_loading) Changed(); }
    partial void OnPreampDbChanged(double value) { if (!_loading) Changed(); }
    partial void OnAutoPreampChanged(bool value) { if (value && !_loading) Changed(bandsChanged: true); }
    private string? _seen;
    private void Changed(bool bandsChanged = false)
    {
        _seen = null; // Whatever the server says next is applied, a refusal included.
        Update(bandsChanged);
        _quietUntil = DateTime.UtcNow + SendDelay + TimeSpan.FromSeconds(2);
        if (SendDelay <= TimeSpan.Zero) { _ = SendAsync(); return; }
        _sendTimer?.Dispose();
        _sendTimer = DispatcherTimer.RunOnce(() => { _sendTimer = null; _ = SendAsync(); }, SendDelay);
    }
    // The room is about to be another: a change still waiting goes to the one it was made for, and the next room's own
    // equalizer shows at once.
    internal void Leave()
    {
        if (_sendTimer is { } waiting) { waiting.Dispose(); _sendTimer = null; _ = SendAsync(); }
        _quietUntil = default; _seen = null;
    }
    // The room and its values as they are now, not when the request's turn comes.
    private Task SendAsync()
    {
        if (client() is not { } room) return Task.CompletedTask;
        var eq = JsonSerializer.SerializeToElement(new { enabled = Enabled, preampDb = Math.Round(PreampDb, 1), bands = Bands.Select(b => b.ToJson()).ToArray() });
        return execute((api, ct) => api.PatchRoomAsync(room, new(Equalizer: eq), ct));
    }

    [RelayCommand] private void UseBasic() => IsAdvanced = false;
    [RelayCommand] private void UseAdvanced() => IsAdvanced = true;
    [RelayCommand] private void Reset() { ReplaceBands(BasicHz.Select(hz => ("peak", hz, BasicQ, 0.0)).ToArray(), preamp: 0); IsAdvanced = false; }
    [RelayCommand] private void AddBand()
    {
        if (!CanAddBand) return;
        ReplaceBands([.. Bands.Select(b => (b.Type.Value, b.FrequencyHz, b.Q, b.GainDb)), ("peak", 1000, 1, 0)]);
    }
    [RelayCommand] private void RemoveBand(EqBand band) =>
        ReplaceBands([.. Bands.Where(b => b != band).Select(b => (b.Type.Value, b.FrequencyHz, b.Q, b.GainDb))]);
    private void ReplaceBands(IReadOnlyList<(string, double, double, double)> bands, double? preamp = null)
    {
        _loading = true;
        try { SetBands(bands); if (preamp is { } p) PreampDb = p; }
        finally { _loading = false; }
        Changed(bandsChanged: preamp is null);
    }

    public Task LoadProfilesAsync() => (read ?? execute)(async (api, ct) => SetProfiles(await api.EqualizerProfilesAsync(ct)));
    // The profiles with their bands, kept to apply one here.
    private Dictionary<string, JsonElement> _profileBands = [];
    private void SetProfiles(JsonElement list)
    {
        var named = list.ValueKind != JsonValueKind.Array ? [] : list.EnumerateArray().Where(p => ClientRow.Text(p, "name") is not null).ToList();
        _profileBands = named.ToDictionary(p => ClientRow.Text(p, "name")!, p => p.Clone());
        Profiles = [.. named.Select(p => (Name: ClientRow.Text(p, "name")!, BuiltIn: ClientRow.Flag(p, "builtIn") == true))
            .Select(p => new SettingOption(p.Name, p.BuiltIn ? p.Name : $"{p.Name} (own)"))];
    }
    // A profile's bands and preamp are copied into the room as an edit here would be; the equalizer stays on or off as
    // it is (the server's profile apply would switch it on).
    partial void OnSelectedProfileChanged(SettingOption? value)
    {
        if (value is null) return;
        SelectedProfile = null;
        if (!_profileBands.TryGetValue(value.Value, out var profile)) return;
        var bands = ClientRow.Property(profile, "bands") is { ValueKind: JsonValueKind.Array } list && list.GetArrayLength() > 0
            ? list.EnumerateArray().Select(b => (ClientRow.Text(b, "type") ?? "peak", ClientRow.Number(b, "frequencyHz") ?? 1000,
                ClientRow.Number(b, "q") ?? 1, ClientRow.Number(b, "gainDb") ?? 0)).ToArray()
            : BasicHz.Select(hz => ("peak", hz, BasicQ, 0.0)).ToArray();
        ReplaceBands(bands, preamp: ClientRow.Number(profile, "preampDb") ?? 0);
        IsAdvanced = !IsBasic();
    }
    [RelayCommand] private Task SaveProfileAsync()
    {
        var name = ProfileName.Trim();
        if (name.Length == 0) return execute((_, _) => throw new ArgumentException(Loc.T("Eq.EnterProfileName")));
        return execute(async (api, ct) =>
        {
            await api.SaveEqualizerProfileAsync(name, Math.Round(PreampDb, 1), Bands.Select(b => b.ToJson()).ToArray(), ct);
            ProfileName = "";
            SetProfiles(await api.EqualizerProfilesAsync(ct));
        });
    }

    // RBJ-cookbook biquads, as the core designs them (ServerCore processing/Equalizer.cpp): the bands' combined gain
    // in dB at hz, preamp left out.
    internal static double BandsDb(IEnumerable<EqBand> bands, double hz, double rate = 48000)
    {
        var w = 2 * Math.PI * hz / rate;
        double c1 = Math.Cos(w), s1 = Math.Sin(w), c2 = Math.Cos(2 * w), s2 = Math.Sin(2 * w), db = 0;
        foreach (var band in bands)
        {
            if (Coefficients(band, rate) is not { } k) continue;
            var (b0, b1, b2, a1, a2) = k;
            double nr = b0 + b1 * c1 + b2 * c2, ni = -(b1 * s1 + b2 * s2), dr = 1 + a1 * c1 + a2 * c2, di = -(a1 * s1 + a2 * s2);
            db += 10 * Math.Log10((nr * nr + ni * ni) / (dr * dr + di * di));
        }
        return db;
    }
    private static (double, double, double, double, double)? Coefficients(EqBand band, double rate)
    {
        var type = band.Type.Value;
        var gain = band.UsesGain ? band.GainDb : 0;
        if (band.UsesGain && gain == 0 || band.Q <= 0) return null;
        var w0 = 2 * Math.PI * Math.Min(band.FrequencyHz, 0.49 * rate) / rate;
        double cos = Math.Cos(w0), alpha = Math.Sin(w0) / (2 * band.Q), a = Math.Pow(10, gain / 40), shelf = 2 * Math.Sqrt(a) * alpha;
        var (b0, b1, b2, a0, a1, a2) = type switch
        {
            "lowShelf" => (a * (a + 1 - (a - 1) * cos + shelf), 2 * a * (a - 1 - (a + 1) * cos), a * (a + 1 - (a - 1) * cos - shelf),
                a + 1 + (a - 1) * cos + shelf, -2 * (a - 1 + (a + 1) * cos), a + 1 + (a - 1) * cos - shelf),
            "highShelf" => (a * (a + 1 + (a - 1) * cos + shelf), -2 * a * (a - 1 + (a + 1) * cos), a * (a + 1 + (a - 1) * cos - shelf),
                a + 1 - (a - 1) * cos + shelf, 2 * (a - 1 - (a + 1) * cos), a + 1 - (a - 1) * cos - shelf),
            "highPass" => ((1 + cos) / 2, -(1 + cos), (1 + cos) / 2, 1 + alpha, -2 * cos, 1 - alpha),
            "lowPass" => ((1 - cos) / 2, 1 - cos, (1 - cos) / 2, 1 + alpha, -2 * cos, 1 - alpha),
            _ => (1 + alpha * a, -2 * cos, 1 - alpha * a, 1 + alpha / a, -2 * cos, 1 - alpha / a),
        };
        return (b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);
    }
}
