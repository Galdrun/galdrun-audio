using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// The Clients page, as the web interface's: a row per client, what the core hears (clients/discovered) joined by
// client id with the rooms the server knows (from the session's snapshots). The discovered clients are read again
// every PollInterval while the page shows, quietly: a failure shows only the rooms, never an error toast.
public sealed partial class ClientsViewModel : ObservableObject
{
    // Its texts read again in another language (the shell, on a change).
    internal void Relocalize() => OnPropertyChanged(string.Empty);
    private readonly Func<Func<MultiroomClient, CancellationToken, Task>, Task> _execute;
    private readonly Func<MultiroomClient?> _client;
    private readonly UiTimer _poll;
    private CancellationTokenSource? _reading;
    private IReadOnlyList<RoomView> _rooms = [];
    private DiscoveredClients? _discovered;
    public ClientsViewModel(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute, Func<MultiroomClient?> client,
        Func<Func<MultiroomClient, CancellationToken, Task>, Task>? read = null)
    {
        _execute = execute; _client = client;
        _poll = new(() => _ = ReadDiscoveredAsync());
        Detail = new(execute, read);
    }
    // The client page (a row's tap), kept up to date with the list.
    public ClientDetailViewModel Detail { get; }
    public event Action? DetailRequested;
    public void OpenDetail(string client)
    {
        Detail.Open(client, Clients.FirstOrDefault(row => row.Id == client), _rooms.FirstOrDefault(room => room.Client == client));
        DetailRequested?.Invoke();
    }
    public ObservableCollection<ClientRow> Clients { get; } = [];
    // The Updates page's rows: a client's page shows its own and its kernel's version and Update.
    private UpdatesViewModel? _updates;
    public UpdatesViewModel? Updates
    {
        get => _updates;
        set
        {
            _updates = value;
            if (value is not null) { value.Rows.CollectionChanged += (_, _) => Update(); Detail.ReadUpdates = () => value.RefreshCountAsync(force: true); }
            Update();
        }
    }
    // The client page shows: only then does it follow the snapshots (each Apply rebuilds much of it, and the room's
    // own volume changes several times a second while a slider is dragged); shown again, it catches up.
    private bool _detailShown;
    public bool DetailShown
    {
        get => _detailShown;
        set { if (_detailShown == value) return; _detailShown = value; if (value) Update(); }
    }
    public ArtworkCache? Artwork { get => Detail.Artwork; set => Detail.Artwork = value; }
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);
    public bool IsEmpty => Clients.Count == 0;

    public void Apply(PlaybackSnapshot snapshot)
    {
        var gone = _rooms.Any(r => snapshot.Rooms.All(n => n.Client != r.Client));
        _rooms = snapshot.Rooms; Update();
        // Forgotten or switched off: which, the core says.
        if (gone && _shown) _ = ReadDiscoveredAsync();
    }
    private bool _shown;
    public void Reset()
    {
        _reading?.Cancel(); _reading = null;
        _rooms = []; _discovered = null;
        Clients.Clear(); OnPropertyChanged(nameof(IsEmpty));
    }
    public void SetShown(bool shown)
    {
        _shown = shown;
        if (shown) { _poll.Start(PollInterval); _ = ReadDiscoveredAsync(); return; }
        _poll.Stop(); _reading?.Cancel(); _reading = null;
    }

    // One read at a time: a tick while one runs is skipped.
    public async Task ReadDiscoveredAsync()
    {
        if (_reading is not null || _client() is not { } api) return;
        var reading = _reading = new CancellationTokenSource();
        try
        {
            var discovered = await api.DiscoveredClientsAsync(reading.Token);
            if (_reading != reading) return;
            _discovered = discovered;
        }
        catch (Exception e) when (e is ApiException or HttpRequestException or OperationCanceledException or JsonException)
        {
            if (_reading != reading) return;
            _discovered = null;
        }
        finally { if (_reading == reading) _reading = null; reading.Dispose(); }
        Update();
    }
    internal DiscoveredClient? Heard(string client) => _discovered?.Clients.FirstOrDefault(c => c.Client == client);

    private void Update()
    {
        var heard = _discovered?.Clients ?? [];
        var rows = heard.Select(c => c.Client).Concat(_rooms.Select(r => r.Client)).Distinct().Select(id =>
        {
            var c = heard.FirstOrDefault(x => x.Client == id); var r = _rooms.FirstOrDefault(x => x.Client == id);
            var row = Clients.FirstOrDefault(x => x.Id == id) ?? new ClientRow(id, _execute, this);
            row.Update = _updates?.Rows.FirstOrDefault(u => u.Client == id && !u.Kernel);
            row.KernelUpdate = _updates?.Rows.FirstOrDefault(u => u.Client == id && u.Kernel);
            row.Apply(c, r, Artwork);
            return row;
        }).OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        if (Detail.Client is { } open && DetailShown) Detail.Apply(rows.FirstOrDefault(row => row.Id == open), _rooms.FirstOrDefault(room => room.Client == open));
        // Rows stay where they are while nothing moved, so a slider being dragged is not rebuilt under the finger.
        if (!rows.SequenceEqual(Clients))
        {
            Clients.Clear();
            foreach (var row in rows) Clients.Add(row);
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    internal static string Show(object? value) => value is JsonElement json ? json.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => Loc.T("Clients.Unknown"),
        JsonValueKind.Object => string.Join(", ", json.EnumerateObject().Select(p => $"{p.Name}: {Show(p.Value)}")),
        JsonValueKind.Array => string.Join("; ", json.EnumerateArray().Select(v => Show(v))),
        _ => json.ToString()
    } : value?.ToString() ?? Loc.T("Clients.Unknown");
}

// A word on a client's row, in the colour of what it says.
public sealed record ClientChip(string Text, IBrush Brush);

// One client's row: who it is, where it stands, its room's volume, and attach/detach and forget.
public sealed partial class ClientRow(string id, Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute, ClientsViewModel owner) : ObservableObject
{
    internal static readonly IBrush Good = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#CBEC97")), Warn = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#EBCB8B")),
        Muted = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#9BA6A3"));
    // An attach or detach waits this long, at most, for the core to report the client where it was pointed.
    public static TimeSpan PointWait { get; set; } = TimeSpan.FromSeconds(10);
    public string Id { get; } = id;
    [ObservableProperty] private string _name = id;
    [ObservableProperty] private string _detail = "";
    [ObservableProperty] private string _address = "";
    // The device's name and address, e.g. for the Updates page.
    [ObservableProperty] private string _place = "";
    [ObservableProperty] private IReadOnlyList<ClientChip> _chips = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRoom))] private RoomVolume? _room;
    // What it last said it runs, and whether it sleeps deeply, for the Updates page while it does not answer.
    public string? Version { get; private set; }
    public bool Asleep { get; private set; }
    // Reachable or not: the row's LED.
    [ObservableProperty] private IBrush _reachBrush = Muted;
    [ObservableProperty] private string _reachLabel = "";
    // Its client's and its kernel's update state, from the Updates page, for its page's Updates; null until read (and
    // for one not online).
    [ObservableProperty] private UpdateRow? _update;
    [ObservableProperty] private UpdateRow? _kernelUpdate;
    [ObservableProperty] private bool _canSetVolume;
    // Switched off (its page's Active): in the list only to be switched on again.
    [ObservableProperty] private bool _inactive;
    // here, pending (pointed here, no session), none, elsewhere, inactive or unknown.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Attached), nameof(AttachLabel))] private string _state = "unknown";
    [ObservableProperty] private bool _canAttach;
    [ObservableProperty] private bool _canForget;
    // Taking a client from another core and forgetting are two taps: the first arms, the second sends.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AttachLabel))] private bool _confirmAttach;
    [ObservableProperty] private bool _confirmForget;
    public bool HasRoom => Room is not null;
    public bool Attached => State is "here" or "pending";
    public string AttachLabel => Loc.T(Attached ? "Clients.Detach" : ConfirmAttach ? "Clients.TakeOver" : "Clients.Attach");
    public IImage? Picture => Room?.Picture;

    internal void Apply(DiscoveredClient? c, RoomView? r, ArtworkCache? artwork)
    {
        var a = r?.Actual;
        Name = !string.IsNullOrEmpty(r?.Name) ? r.Name : c?.Name ?? Id;
        if (r is null) Room = null;
        else if (Room is null)
        {
            Room = new RoomVolume(Id, execute);
            Room.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(RoomVolume.Picture)) OnPropertyChanged(nameof(Picture)); };
            if (artwork is not null) _ = Room.LoadPictureAsync(artwork);
            OnPropertyChanged(nameof(Picture));
        }
        Room?.Apply(r!);
        CanSetVolume = Text(a?.VolumeControl, "effective") != "disabled";
        // Its room is back before the next look at who is heard.
        Inactive = c is { Active: false } && r is null;
        var (state, brush, text) = Inactive ? ("inactive", Muted, Loc.T("Clients.Inactive")) : c is not null ? Attachment(c)
            : a?.Connected == true ? ("here", Good, Loc.T("Clients.AttachedHere")) : ("unknown", Muted, Loc.T("Clients.NotHeard"));
        State = state;
        (ReachBrush, ReachLabel) = a?.Connected == true || c?.Connected == true ? (Good, Loc.T("Clients.Connected"))
            : Inactive ? (Muted, Loc.T("Clients.Inactive")) : c is { Present: true } ? (Warn, Loc.T("Clients.ReachableNotHere")) : (Muted, Loc.T("Clients.NotReachable"));
        if (state != "elsewhere") ConfirmAttach = false;
        CanAttach = !Inactive && (c is not null || Attached) && c is not { Present: false };
        CanForget = r is not null ? a?.Connected != true : c is { Present: false };
        if (!CanForget) ConfirmForget = false;
        var system = a?.System;
        Version = c?.ClientVersion; Asleep = a?.PowerState == "sleep";
        Detail = string.Join(" · ", new[] { c?.Host ?? Text(system, "machineModel") ?? c?.Platform, Id }.Where(s => !string.IsNullOrEmpty(s)));
        Place = string.Join(" · ", new[] { c?.Host ?? Text(system, "machineModel") ?? c?.Platform, c?.Address ?? a?.Address }.Where(s => !string.IsNullOrEmpty(s)));
        Address = string.Join(" · ", new[] { c?.Address ?? a?.Address, c?.ClientVersion is { } version ? $"v{version}" : null }.Where(s => !string.IsNullOrEmpty(s)));
        List<ClientChip> chips = [new(text, brush)];
        if (a?.PowerState is { } power) chips.Add(new(PowerLabel(power), power == "on" ? Good : Warn));
        if (BitPerfect(a) is { } bitPerfect) chips.Add(bitPerfect ? new(Loc.T("Clients.BitPerfect"), Good) : new(Loc.T("Clients.NotBitPerfect"), Warn));
        if (Text(system, "networkLink") is "wifi")
            chips.Add(new(Number(system, "wifiRssiDbm") is { } dbm ? $"WLAN {dbm:0} dBm" : "WLAN", Number(system, "wifiRssiDbm") is < -75 ? Warn : Muted));
        else if (Text(system, "networkLink") is "ethernet") chips.Add(new("ETH", Muted));
        // A new list rebuilds the chips' controls: only when they changed.
        if (!chips.SequenceEqual(Chips)) Chips = chips;
    }

    // Where a client stands, from the core's view (the web interface's attachment()).
    private static (string, IBrush, string) Attachment(DiscoveredClient c) =>
        c.Connected ? ("here", Good, Loc.T("Clients.AttachedHere"))
        : c.Server == "" ? ("none", Warn, Loc.T("Clients.Unattached"))
        : c.Server is null ? ("unknown", Muted, Loc.T("Clients.NotSaid"))
        : c.AttachedHere ? ("pending", Warn, Loc.T("Clients.NoSession"))
        : ("elsewhere", Muted, Loc.T("Clients.AttachedTo", c.Server));
    internal static string PowerLabel(string state) => state switch
    {
        "on" => Loc.T("Power.On"), "standby" => Loc.T("Power.Standby"), "standbyManual" => Loc.T("Power.StandbyManual"),
        "sleep" => Loc.T("Power.Sleep"), "sleepButtonOnly" => Loc.T("Power.SleepButtonOnly"), _ => state
    };
    // The source's own samples reach the device: the core sends them unchanged and nothing on the client changes
    // them after it (software volume below full or muted, normalization, a shared output). Null without a plan.
    internal static bool? BitPerfect(RoomActual? a)
    {
        if (a?.Plan is not { } plan) return null;
        var scaling = Flag(a.VolumeControl, "normalization") == true || (Text(a.VolumeControl, "effective") == "software"
            && ((Number(a.Settings, "volume") ?? 1) < 1 || Flag(a.Settings, "muted") == true));
        return plan.BitPerfect && !scaling && Text(a.Capabilities, "accessMode") != "shared";
    }
    internal static JsonElement? Property(JsonElement? json, string name) =>
        json is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var value) ? value : null;
    internal static string? Text(JsonElement? json, string name) => Property(json, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    internal static double? Number(JsonElement? json, string name) => Property(json, name) is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : null;
    internal static bool? Flag(JsonElement? json, string name) => Property(json, name)?.ValueKind switch
    { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };

    // Points the client at this core or at none, then reads the discovered clients until the core reports it there.
    [RelayCommand] private async Task ToggleAttachAsync()
    {
        var attach = !Attached;
        if (attach && State == "elsewhere" && !ConfirmAttach) { ConfirmAttach = true; return; }
        ConfirmAttach = false;
        var sent = false;
        await execute(async (api, ct) => { if (attach) await api.AttachClientAsync(Id, ct); else await api.DetachClientAsync(Id, ct); sent = true; });
        if (!sent) return;
        var until = DateTime.UtcNow + PointWait;
        while (DateTime.UtcNow < until)
        {
            await owner.ReadDiscoveredAsync();
            var state = owner.Heard(Id) is { } c ? Attachment(c).Item1 : "gone";
            if (attach ? state == "here" : state is not ("here" or "pending")) break;
            await Task.Delay(500);
        }
    }
    [RelayCommand] private void Open() => owner.OpenDetail(Id);
    [RelayCommand] private async Task ForgetAsync()
    {
        if (!CanForget) return;
        if (!ConfirmForget) { ConfirmForget = true; return; }
        ConfirmForget = false;
        await execute((api, ct) => api.ForgetRoomAsync(Id, ct));
        await owner.ReadDiscoveredAsync();
    }
}
