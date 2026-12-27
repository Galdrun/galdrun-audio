using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

// The Clients page, as the web interface's: a row per client, what the core hears (clients/discovered) joined by
// client id with the rooms the server knows (from the session's snapshots), and the UPnP speakers on the network. The discovered clients are read again
// every PollInterval while the page shows, quietly: a failure shows only the rooms, never an error toast.
public sealed partial class ClientsViewModel : ObservableObject
{
    // Its texts read again in another language (the shell, on a change).
    internal void Relocalize() => OnPropertyChanged(string.Empty);
    private readonly Func<Func<MultiroomClient, CancellationToken, Task>, Task> _execute;
    private readonly Func<MultiroomClient?> _client;
    private readonly UiTimer _poll, _search;
    private CancellationTokenSource? _reading;
    private IReadOnlyList<RoomView> _rooms = [];
    private DiscoveredClients? _discovered;
    public ClientsViewModel(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute, Func<MultiroomClient?> client,
        Func<Func<MultiroomClient, CancellationToken, Task>, Task>? read = null)
    {
        _execute = execute; _client = client;
        _poll = new(() => _ = ReadDiscoveredAsync());
        _search = new(() => _ = SearchSpeakersAsync());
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
        set { if (_detailShown == value) return; _detailShown = value; Detail.SetShown(value); if (value) Update(); }
    }
    public ArtworkCache? Artwork { get => Detail.Artwork; set => Detail.Artwork = value; }
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan SearchInterval { get; set; } = TimeSpan.FromSeconds(30);
    // What the page lists of them: the UPnP devices last, narrowed by the filter.
    public ObservableCollection<ClientRow> Listed { get; } = [];
    public static IReadOnlyList<SettingOption> Filters { get; } = [new("all", "Home.All"), new("galdrun", "Galdrun"), new("upnp", "UPnP")];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsSearching), nameof(IsEmpty), nameof(EmptyText))] private SettingOption _filter = Filters[0];
    partial void OnFilterChanged(SettingOption value) => List();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsSearching), nameof(IsEmpty))] private bool _isSearching;
    public bool ShowsSearching => IsSearching && Filter?.Value != "galdrun";
    public bool IsEmpty => Listed.Count == 0 && !ShowsSearching;
    public string EmptyText => Loc.T(Filter?.Value == "upnp" ? "Upnp.NoneFound" : "Clients.NoClientHeardYet");
    private void List()
    {
        var rows = Clients.Where(r => Filter?.Value switch { "galdrun" => !r.PlaysUpnp, "upnp" => r.PlaysUpnp, _ => true }).OrderBy(r => r.PlaysUpnp).ToArray();
        // Rows stay where they are while nothing moved, so a button is not rebuilt under the finger.
        if (rows.SequenceEqual(Listed)) return;
        Listed.Clear();
        foreach (var row in rows) Listed.Add(row);
        OnPropertyChanged(nameof(IsEmpty));
    }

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
        _rooms = []; _discovered = null; _upnp = null; _speakers = [];
        Clients.Clear(); List();
    }
    public void SetShown(bool shown)
    {
        _shown = shown;
        if (shown) { _poll.Start(PollInterval); _search.Start(SearchInterval); _ = ReadDiscoveredAsync(); _ = SearchSpeakersAsync(); return; }
        _poll.Stop(); _search.Stop(); _reading?.Cancel(); _reading = null;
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
    // UPnP speakers as rooms: the server runs their clients. Null on a server without them. The speakers on the network
    // that are no rooms yet are rows as an unattached client's: searched when the page opens and every SearchInterval, quietly.
    private UpnpRooms? _upnp;
    private bool _searching; // IsSearching: the search itself, on a server that can
    internal bool IsUpnp(string client) => _upnp?.Rooms.Any(r => r.Client == client) == true;
    // Any UPnP device, whoever runs its client: never on the Updates page.
    internal bool PlaysUpnp(string client) => IsUpnp(client) || Clients.Any(r => r.Id == client && r.PlaysUpnp);
    private IReadOnlyList<UpnpSpeaker> _speakers = [];
    public async Task ReadUpnpAsync()
    {
        if (_client() is not { } api) return;
        try { _upnp = await api.UpnpRoomsAsync(CancellationToken.None); }
        catch (Exception e) when (e is ApiException or HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException) { return; }
        Update();
    }
    public async Task SearchSpeakersAsync()
    {
        if (_searching) return;
        _searching = true;
        try
        {
            await ReadUpnpAsync();
            if (_upnp?.Supported != true || _client() is not { } api) return;
            IsSearching = true;
            var found = await api.UpnpSpeakersAsync(CancellationToken.None);
            if (_client() != api) return; // another server by now
            _speakers = found; Update();
        }
        catch (Exception e) when (e is ApiException or HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException) { }
        finally { _searching = IsSearching = false; }
    }
    // Attaching a speaker makes it a room; its row becomes the room's when the core hears the room's client.
    internal async Task AttachSpeakerAsync(UpnpSpeaker speaker)
    {
        var added = false;
        await _execute(async (api, ct) => { await api.AddUpnpRoomAsync(speaker.Udn, RoomName(speaker.Name), ct); added = true; });
        if (!added) return;
        await ReadUpnpAsync();
        var until = DateTime.UtcNow + ClientRow.PointWait;
        while (DateTime.UtcNow < until && RoomOf(speaker) is { } room)
        {
            await ReadDiscoveredAsync();
            if (Heard(room) is { Connected: true }) break;
            await Task.Delay(500);
        }
    }
    private string? RoomOf(UpnpSpeaker speaker) =>
        _upnp?.Rooms.FirstOrDefault(r => string.Equals(r.Udn, speaker.Udn, StringComparison.OrdinalIgnoreCase))?.Client;
    // A room's name is at most 64 bytes of UTF-8.
    private static string RoomName(string name)
    {
        name = name.Trim();
        while (System.Text.Encoding.UTF8.GetByteCount(name) > 64) name = name[..^(char.IsLowSurrogate(name[^1]) ? 2 : 1)];
        return name.Trim();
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
        }).Concat(_speakers.Where(s => RoomOf(s) is not { } room || heard.All(c => c.Client != room) && _rooms.All(r => r.Client != room)).Select(s =>
        {
            var row = Clients.FirstOrDefault(x => x.Id == s.Udn) ?? new ClientRow(s.Udn, _execute, this);
            row.Apply(s, RoomOf(s) is not null);
            return row;
        })).OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        if (Detail.Client is { } open && DetailShown) Detail.Apply(rows.FirstOrDefault(row => row.Id == open), _rooms.FirstOrDefault(room => room.Client == open));
        if (!rows.SequenceEqual(Clients))
        {
            Clients.Clear();
            foreach (var row in rows) Clients.Add(row);
        }
        List();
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

// One client's row: who it is, where it stands, and attach/detach and forget. A UPnP speaker that is no room yet has
// one too, its id the speaker's UDN.
public sealed partial class ClientRow(string id, Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute, ClientsViewModel owner) : ObservableObject
{
    internal static readonly IBrush Good = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#CBEC97")), Warn = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#EBCB8B")),
        Muted = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#9BA6A3")),
        Upnp = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#8FC1E3"));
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
    // A UPnP speaker's room: the server runs its client, so it can be removed while connected.
    public bool IsUpnp { get; private set; }
    private UpnpSpeaker? _speaker;
    public bool IsSpeaker => _speaker is not null;
    // A UPnP device, a room or not: its badge, its place in the list and the filter.
    public bool PlaysUpnp { get; private set; }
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
        IsUpnp = owner.IsUpnp(Id);
        CanForget = IsUpnp || (r is not null ? a?.Connected != true : c is { Present: false });
        if (!CanForget) ConfirmForget = false;
        var system = a?.System;
        Version = c?.ClientVersion; Asleep = a?.PowerState == "sleep";
        Detail = string.Join(" · ", new[] { c?.Host ?? Text(system, "machineModel") ?? c?.Platform, Id }.Where(s => !string.IsNullOrEmpty(s)));
        Place = string.Join(" · ", new[] { c?.Host ?? Text(system, "machineModel") ?? c?.Platform, c?.Address ?? a?.Address }.Where(s => !string.IsNullOrEmpty(s)));
        Address = string.Join(" · ", new[] { c?.Address ?? a?.Address, c?.ClientVersion is { } version ? $"v{version}" : null }.Where(s => !string.IsNullOrEmpty(s)));
        List<ClientChip> chips = [new(text, brush)];
        PlaysUpnp = IsUpnp || Unsynchronized(a);
        if (PlaysUpnp) chips.Insert(0, new("UPnP", Upnp));
        if (a?.PowerState is { } power) chips.Add(new(PowerLabel(power), power == "on" ? Good : Warn));
        if (BitPerfect(a) is { } bitPerfect) chips.Add(bitPerfect ? new(Loc.T("Clients.BitPerfect"), Good) : new(Loc.T("Clients.NotBitPerfect"), Warn));
        if (Text(system, "networkLink") is "wifi")
            chips.Add(new(Number(system, "wifiRssiDbm") is { } dbm ? $"WLAN {dbm:0} dBm" : "WLAN", Number(system, "wifiRssiDbm") is < -75 ? Warn : Muted));
        else if (Text(system, "networkLink") is "ethernet") chips.Add(new("ETH", Muted));
        // A new list rebuilds the chips' controls: only when they changed.
        if (!chips.SequenceEqual(Chips)) Chips = chips;
    }

    // A UPnP speaker on the network; pending: it is a room, whose client the core does not hear yet.
    internal void Apply(UpnpSpeaker speaker, bool pending)
    {
        if (_speaker == speaker && State == (pending ? "pending" : "none")) return;
        _speaker = speaker; PlaysUpnp = true; OnPropertyChanged(nameof(IsSpeaker));
        Name = speaker.Name; Detail = speaker.Model ?? ""; Address = speaker.Address ?? "";
        State = pending ? "pending" : "none"; CanAttach = !pending;
        (ReachBrush, ReachLabel) = (Warn, Loc.T("Clients.ReachableNotHere"));
        Chips = [new("UPnP", Upnp), new(Loc.T(pending ? "Clients.NoSession" : "Clients.Unattached"), Warn)];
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
        return plan.BitPerfect && !scaling && !Unsynchronized(a) && Text(a.Capabilities, "accessMode") != "shared";
    }
    // Another device plays at its own pace (a UPnP speaker): 1 to 2 s late, never in sync with other rooms.
    internal static bool Unsynchronized(RoomActual? a) => Flag(a?.Capabilities, "unsynchronized") == true;
    internal static JsonElement? Property(JsonElement? json, string name) =>
        json is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var value) ? value : null;
    internal static string? Text(JsonElement? json, string name) => Property(json, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    internal static double? Number(JsonElement? json, string name) => Property(json, name) is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : null;
    internal static bool? Flag(JsonElement? json, string name) => Property(json, name)?.ValueKind switch
    { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };

    // Points the client at this core or at none, then reads the discovered clients until the core reports it there.
    [RelayCommand] private async Task ToggleAttachAsync()
    {
        if (_speaker is { } speaker) { await owner.AttachSpeakerAsync(speaker); return; }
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
        await execute((api, ct) => IsUpnp ? api.RemoveUpnpRoomAsync(Id, ct) : api.ForgetRoomAsync(Id, ct));
        if (IsUpnp) _ = owner.SearchSpeakersAsync(); // it is found again
        await owner.ReadDiscoveredAsync();
    }
}
