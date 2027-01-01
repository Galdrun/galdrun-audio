using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using Multiroom.App.Api;

namespace Multiroom.App;

public sealed partial class PlaybackViewModel : ObservableObject
{
    // Its texts read again in another language (the shell, on a change).
    internal void Relocalize() => OnPropertyChanged(string.Empty);
    private readonly Func<Func<MultiroomClient, CancellationToken, Task>, Task> _execute;
    // What the server said last, and what shows: the same with the changes made here laid over it (_held).
    private PlaybackSnapshot _served = new([], []);
    private PlaybackSnapshot _snapshot = new([], []);
    private readonly Dictionary<(string Zone, string Key), Func<ZoneView, ZoneView>> _held = [];
    // Each zone's volume as moved here, and its sending: a zone left while its volume is on the way keeps its own value.
    private sealed class ZoneVolumeSend(LatestValue send) { public LatestValue Send { get; } = send; public double Wanted { get; set; } }
    private readonly Dictionary<string, ZoneVolumeSend> _zoneVolumeSends = [];
    private bool _applyingZoneVolume;
    private readonly TimeProvider _time;
    private long _positionAt;
    private readonly Dictionary<string, long> _positionSamples = [];
    private bool _scrubbing;
    private string? _scrubZone;
    private long? _scrubItem;
    private ItemRef? _markItem;
    private ItemStatus? _marks;
    private CancellationTokenSource? _markRead;
    private int _markVersion;
    private readonly Dictionary<string, (DateTimeOffset End, long Sampled, int Seconds)> _sleepDeadlines = [];
    public string? PreferredZone { get; set; }
    public PlaybackViewModel(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute, TimeProvider? time = null)
    { _execute = execute; _time = time ?? TimeProvider.System; WatchTransport(); }
    public ObservableCollection<QueueRow> Items { get; } = [];
    [ObservableProperty] private IReadOnlyList<string> _zones = [];
    [ObservableProperty] private string? _selectedZone;
    // The zones as people call them, in Zones' order; a picker selects by Zone (the id).
    [ObservableProperty] private IReadOnlyList<ZoneChoice> _zoneChoices = [];
    [ObservableProperty] private QueueRow? _selectedItem;
    [ObservableProperty] private string _title = Loc.T("Playback.NothingPlaying");
    [ObservableProperty] private string _subtitle = Loc.T("Playback.ChooseMusic");
    [ObservableProperty] private string _transport = "Stopped";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RepeatLabel))] private string _repeat = "Off";
    public string RepeatLabel => Loc.T("Transport.Repeat", Loc.T("Repeat." + Repeat));
    [ObservableProperty] private bool _shuffle;
    [ObservableProperty] private bool _canSeek;
    [ObservableProperty] private decimal _seekSeconds;
    [ObservableProperty] private string _duration = "";
    [ObservableProperty] private IReadOnlyList<RoomView> _rooms = [];
    [ObservableProperty] private ArtworkCache? _artwork;
    // The volume page: the selected zone's volume in percent, and each of its rooms'.
    [ObservableProperty] private double _zoneVolume;
    public ObservableCollection<RoomVolume> RoomVolumes { get; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PositionText))] private double _progressSeconds;
    // A book's (a group) is the whole book's, as its position is.
    private static TimeSpan? LengthOf(QueueState? queue, QueueItem? item) => item?.Item is MediaGroup book
        ? queue?.DurationMs is { } ms ? TimeSpan.FromMilliseconds(ms) : book.Duration : item?.Track?.Duration;
    public double TrackLengthSeconds => Math.Max(0, LengthOf(Queue, Current)?.TotalSeconds ?? 0);
    public double ProgressMaximum => Math.Max(1, TrackLengthSeconds);
    public bool CanScrub => CanSeekCurrent && TrackLengthSeconds > 0;
    public bool HasPosition => Queue?.PositionMs is >= 0;
    public bool IsScrubbing => _scrubbing;
    public string PositionText => _scrubbing || HasPosition ? FormatPosition(ProgressSeconds) : "—:—";
    public string LengthText => Current?.Station is not null ? "LIVE" : TrackLengthSeconds > 0 ? FormatPosition(TrackLengthSeconds) : "—:—";
    public string QueuePosition => Queue?.Current is { } id && Queue.Items.ToList().FindIndex(item => item.Id == id) is var index && index >= 0
        ? $"{index + 1} / {Queue.Items.Count}" : "";
    private static string FormatPosition(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
    public bool IsPlaying => Queue?.Transport is QueueTransport.Playing or QueueTransport.Starting;
    public string PlayPauseLabel => Loc.T(IsPlaying ? "Playback.Pause" : "Playback.Play");
    public string? ZoneName => _snapshot.Zones.FirstOrDefault(z => z.Zone == SelectedZone)?.DisplayName ?? SelectedZone;
    // Every room the server knows (Timed plays picks among them).
    public IReadOnlyList<RoomView> AllRooms => _snapshot.Rooms;
    public string ZoneNameOf(string zone) => _snapshot.Zones.FirstOrDefault(z => z.Zone == zone)?.DisplayName ?? zone;
    // How the zone switcher and Zone Setup show what is offline (Settings → App, the shell sets it).
    private OfflineRooms _offlineRooms = OfflineRooms.GreyedOut;
    public OfflineRooms OfflineRooms { get => _offlineRooms; set { if (_offlineRooms == value) return; _offlineRooms = value; Update(); } }
    // A room in deep sleep is not offline: the core wakes it. A zone is when all its rooms are.
    private static bool IsOffline(RoomView room) => room.Actual?.CanPlay != true;
    private bool IsOffline(string? zone) => _snapshot.Rooms.Where(r => r.Desired.Zone == zone).ToArray() is { Length: > 0 } rooms && rooms.All(IsOffline);
    private bool IsGreyed(string? zone) => OfflineRooms == OfflineRooms.GreyedOut && IsOffline(zone);
    public bool ZoneGreyed => IsGreyed(SelectedZone);
    // The zones the bottom selector steps through; with offline rooms hidden, the selected one stays until it is left.
    private List<string> SwipeZones => Zones.Where(zone => OfflineRooms != OfflineRooms.No || zone == SelectedZone || !IsOffline(zone)).ToList();
    public string ZonePosition => Loc.T("Playback.ZonePosition", SwipeZones.IndexOf(SelectedZone ?? "") + 1, SwipeZones.Count, ZoneName);
    public IReadOnlyList<bool> ZoneIndicators => SwipeZones.Select(zone => zone == SelectedZone).ToArray();
    public ZoneDesired? ZoneSettings => _snapshot.Zones.FirstOrDefault(z => z.Zone == SelectedZone)?.Desired;
    public bool ZoneMuted => ZoneSettings?.Muted == true;
    public string ZoneMuteLabel => Loc.T(ZoneMuted ? "Playback.UnmuteZone" : "Playback.MuteZone");
    public bool CanSetZoneVolume => HasZone && ZoneSettings?.Volume is not null;
    public bool CanMuteZone => HasZone && ZoneSettings?.Muted is not null;
    // The zone's AutoFill (the queue page's header switches it); absent when the server has none.
    private AutoFillView? AutoFill => _snapshot.Zones.FirstOrDefault(z => z.Zone == SelectedZone)?.AutoFill;
    public bool CanAutoFill => HasZone && AutoFill is not null;
    public bool IsAutoFillOn => AutoFill?.Enabled == true;
    // As the web interface: on but held back by repeat all or shuffle (read off the queue, which follows a toggle at
    // once) or by a fill that found nothing.
    public string AutoFillLabel =>
        Loc.T(!IsAutoFillOn ? "Playback.AutoFillOff"
        : AutoFill!.Filling ? "Playback.AutoFillFilling"
        : Queue?.Repeat == RepeatMode.All ? "Playback.AutoFillRepeat"
        : Queue?.Shuffle == true ? "Playback.AutoFillShuffle"
        : AutoFill.Waiting == "nothingAdded" ? "Playback.AutoFillNothing"
        : "Playback.AutoFillOn");
    [RelayCommand] private Task ToggleAutoFillAsync()
    {
        var on = IsAutoFillOn;
        if (SelectedZone is not { } zone) return Task.CompletedTask;
        return ChangeZoneAsync(zone, "autoFill", z => z.AutoFill is { } fill ? z with { AutoFill = fill with { Enabled = !on } } : z, async (api, ct) =>
        {
            var result = await api.SetAutoFillAsync(zone, !on, ct);
            ct.ThrowIfCancellationRequested();
            Apply(_served with { Zones = _served.Zones.Select(z => z.Zone == zone ? result : z).ToArray() });
            AutoFillSwitched?.Invoke(result.AutoFill?.Enabled ?? !on);
        });
    }
    // AutoFill was switched from here: on or off (the shell says so for a moment).
    public event Action<bool>? AutoFillSwitched;
    public ObservableCollection<RoomChoice> Membership { get; } = [];
    // Zone Setup's rows. A hidden offline room stays in Membership: saving sends the zone's whole list, and it must keep its place.
    [ObservableProperty] private IReadOnlyList<RoomChoice> _shownRooms = [];
    public string? CurrentArtwork => Current?.Item.ArtworkId;
    public bool CanSeekCurrent => IsSeekCandidate(Current);
    public ItemRef? CurrentMarkItem => Current?.Track is { } track ? new(LikeKind.Track, track.ProviderId, track.ProviderItemId)
        : Current?.Station is { } station ? new(LikeKind.Station, station.ProviderId, station.ProviderItemId) : null;
    public bool CanFavoriteCurrent => CurrentMarkItem is not null && _marks is not null;
    public bool FavoriteSaved => _marks?.Favorite == true;
    public string FavoriteLabel => Loc.T(FavoriteSaved ? "Playback.RemoveFavourite" : "Playback.AddFavourite");
    private ItemStatus? _likeMarks;
    private ItemRef? _likeItem;
    public Track? CurrentLikeTrack => Current?.Track ?? (Current?.Station is not null
        ? _snapshot.Zones.FirstOrDefault(z => z.Zone == SelectedZone)?.RadioTrack : null);
    public ItemRef? CurrentLikeItem => CurrentLikeTrack is { } track ? new(LikeKind.Track, track.ProviderId, track.ProviderItemId) : null;
    public bool CanLikeCurrent => CurrentLikeItem is not null && _likeMarks is not null;
    public bool Liked => _likeMarks?.Liked == true;
    public string LikeLabel => Loc.T(Liked ? "Playback.Unlike" : "Playback.Like");
    public bool IsRepeatEnabled => Queue?.Repeat is RepeatMode.All or RepeatMode.One;
    public bool IsRepeatOne => Queue?.Repeat == RepeatMode.One;
    public bool HasZone => SelectedZone is not null;
    public bool IsEmpty => Items.Count == 0;
    public QueueState? Queue => _snapshot.Zones.FirstOrDefault(z => z.Zone == SelectedZone)?.Queue;
    public QueueItem? Current => Queue?.Items.FirstOrDefault(i => i.Id == Queue.Current);
    public static bool IsSeekCandidate(QueueItem? item) => item?.Item is Track or MediaGroup;

    // A change shows as it is tapped, over the snapshots too: one read before the server took it still carries the old
    // value, which showed for a moment before the new one. Refused, the server's value shows again.
    private async Task ChangeZoneAsync(string zone, string key, Func<ZoneView, ZoneView> change, Func<MultiroomClient, CancellationToken, Task> send)
    {
        _held[(zone, key)] = change;
        Apply(_served);
        var taken = false;
        try { await _execute(async (api, ct) => { await send(api, ct); taken = true; }); }
        finally { if (taken) _ = ReleaseLaterAsync(zone, key, change); else Release(zone, key, change); }
    }
    // What the server just answered, kept over the snapshots read before it.
    private void HoldAnswer(string zone, string key, Func<ZoneView, ZoneView> answer)
    {
        _held[(zone, key)] = answer;
        _ = ReleaseLaterAsync(zone, key, answer);
    }
    private async Task ReleaseLaterAsync(string zone, string key, Func<ZoneView, ZoneView> change)
    {
        await Task.Delay(LatestValue.Hold);
        Release(zone, key, change);
    }
    // Unless a newer change of the same is held by now.
    private void Release(string zone, string key, Func<ZoneView, ZoneView> change)
    {
        if (_held.GetValueOrDefault((zone, key)) != change) return;
        _held.Remove((zone, key));
        Apply(_served);
    }

    public void Apply(PlaybackSnapshot served)
    {
        var snapshot = _held.Count == 0 ? served : served with
        { Zones = [.. served.Zones.Select(z => _held.Where(h => h.Key.Zone == z.Zone).Aggregate(z, (zone, h) => h.Value(zone)))] };
        foreach (var zone in served.Zones)
            if (!ReferenceEquals(zone.Queue, _served.Zones.FirstOrDefault(previous => previous.Zone == zone.Zone)?.Queue))
                _positionSamples[zone.Zone] = _time.GetTimestamp();
        foreach (var removed in _positionSamples.Keys.Where(name => !snapshot.Zones.Any(zone => zone.Zone == name)).ToArray())
            _positionSamples.Remove(removed);
        // Each running sleep timer's deadline on this device's clock, taken when its end is first seen.
        foreach (var zone in snapshot.Zones)
            if (zone.SleepTimer is { Active: true, EndsAt: { } end })
            { if (_sleepDeadlines.GetValueOrDefault(zone.Zone).End != end) _sleepDeadlines[zone.Zone] = (end, _time.GetTimestamp(), zone.SleepTimer.RemainingSeconds); }
            else _sleepDeadlines.Remove(zone.Zone);
        foreach (var removed in _sleepDeadlines.Keys.Where(name => !snapshot.Zones.Any(zone => zone.Zone == name)).ToArray())
            _sleepDeadlines.Remove(removed);
        _served = served; _snapshot = snapshot;
        var names =snapshot.Zones.Select(z => z.Zone).ToArray();
        if (!Zones.SequenceEqual(names)) Zones = names;
        var choices = snapshot.Zones.Select(z => new ZoneChoice(z.Zone, z.DisplayName)).ToArray();
        if (!ZoneChoices.SequenceEqual(choices)) ZoneChoices = choices;
        if (SelectedZone is null || !Zones.Contains(SelectedZone))
            SelectedZone = PreferredZone is { } preferred && Zones.Contains(preferred) && (OfflineRooms != OfflineRooms.No || !IsOffline(preferred)) ? preferred
                : Zones.FirstOrDefault(zone => !IsOffline(zone)) ?? Zones.FirstOrDefault();
        if (SelectedZone is not null) PreferredZone = SelectedZone;
        Update();
    }

    partial void OnSelectedZoneChanged(string? value)
    { SelectedItem = null; Membership.Clear(); Update(); OnPropertyChanged(nameof(HasZone)); }
    // Moved by hand: sent as it moves, the newest value once the one before is answered.
    partial void OnZoneVolumeChanged(double value)
    {
        if (_applyingZoneVolume || SelectedZone is null) return;
        _ = SetZoneVolumeAsync();
    }
    partial void OnSelectedItemChanged(QueueRow? value) => CanSeek = IsSeekCandidate(value?.Item ?? Current);

    private void Update()
    {
        _positionAt = _positionSamples.GetValueOrDefault(SelectedZone ?? "");
        if (_scrubbing && (_scrubZone != SelectedZone || _scrubItem != Current?.Id)) CancelScrub();
        var zone = _snapshot.Zones.FirstOrDefault(z => z.Zone == SelectedZone);
        var queue = zone?.Queue;
        var item = Current;
        if (_markItem != CurrentMarkItem || _likeItem != CurrentLikeItem)
        {
            _markItem = CurrentMarkItem; _likeItem = CurrentLikeItem; CancelMarks();
            OnPropertyChanged(nameof(CurrentMarkItem));
        }
        (Title, Subtitle) = Describe(zone, item);
        Transport = queue?.Transport.ToString() ?? "Stopped";
        Repeat = queue?.Repeat.ToString() ?? "Off";
        Shuffle = queue?.Shuffle ?? false;
        // Not while a moved volume is still being sent: the dial would jump back to the value before.
        // Held only for the zone just set: another zone picked shows its own at once.
        _applyingZoneVolume = true;
        ZoneVolume = _zoneVolumeSends.GetValueOrDefault(SelectedZone ?? "") is { Send.Holding: true } moved ? moved.Wanted : VolumeOf(SelectedZone);
        _applyingZoneVolume = false;
        Duration = LengthOf(queue, item) is { } length ? length.ToString(@"h\:mm\:ss") : item?.Station is not null ? "LIVE" : "";
        var selectedId = SelectedItem?.Item.Id;
        var desired = (queue?.Items ?? []).Select((q, i) => new QueueRow(q, q.Id == queue?.Current, i + 1)).ToArray();
        // Only replace rows which actually changed, preserving scrolling and selection on unrelated events.
        for (var i = 0; i < desired.Length; i++)
        {
            if (i >= Items.Count) Items.Add(desired[i]);
            else if (Items[i] != desired[i]) Items[i] = desired[i];
        }
        while (Items.Count > desired.Length) Items.RemoveAt(Items.Count - 1);
        SelectedItem = Items.FirstOrDefault(r => r.Item.Id == selectedId);
        if (_marked.RemoveWhere(id => !Items.Any(row => row.Item.Id == id)) > 0) MarksUpdated();
        OnPropertyChanged(nameof(CanClear)); OnPropertyChanged(nameof(MarkAllLabel));
        CanSeek = IsSeekCandidate(SelectedItem?.Item ?? Current);
        Rooms = _snapshot.Rooms.Where(r => r.Desired.Zone == SelectedZone || r.Actual?.Zone == SelectedZone).ToArray();
        var volumes = Rooms.Select(r => RoomVolumes.FirstOrDefault(v => v.Client == r.Client) ?? NewRoomVolume(r.Client)).ToArray();
        for (var i = 0; i < volumes.Length; i++) volumes[i].Apply(Rooms[i]);
        if (!RoomVolumes.SequenceEqual(volumes)) { RoomVolumes.Clear(); foreach (var row in volumes) RoomVolumes.Add(row); }
        foreach (var room in _snapshot.Rooms)
        {
            var choice = Membership.FirstOrDefault(c => c.Client == room.Client);
            if (choice is null) Membership.Add(NewRoomChoice(room));
            else if (choice.Name != room.DisplayName) choice.Name = room.DisplayName;
            else if (!choice.Dirty) choice.Reset(room.Desired.Zone == SelectedZone);
            choice = Membership.First(c => c.Client == room.Client);
            choice.Unsynchronized = ClientRow.Unsynchronized(room.Actual);
            choice.Greyed = OfflineRooms == OfflineRooms.GreyedOut && IsOffline(room);
        }
        for (var i = Membership.Count - 1; i >= 0; i--)
            if (!_snapshot.Rooms.Any(r => r.Client == Membership[i].Client)) Membership.RemoveAt(i);
        var shown = Membership.Where(c => OfflineRooms != OfflineRooms.No || !IsOffline(_snapshot.Rooms.First(r => r.Client == c.Client))).ToArray();
        if (!ShownRooms.SequenceEqual(shown)) ShownRooms = shown;
        OnPropertyChanged(nameof(GroupsUnsynchronized));
        OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(HasZone));
        OnPropertyChanged(nameof(CurrentArtwork));
        OnPropertyChanged(nameof(CanSeekCurrent));
        foreach (var property in new[] { nameof(IsPlaying), nameof(PlayPauseLabel), nameof(ZoneName), nameof(ZonePosition), nameof(ZoneIndicators), nameof(ZoneGreyed),
            nameof(ZoneMuted), nameof(ZoneMuteLabel), nameof(CanSetZoneVolume), nameof(CanMuteZone),
            nameof(CanAutoFill), nameof(IsAutoFillOn), nameof(AutoFillLabel),
            nameof(TrackLengthSeconds), nameof(ProgressMaximum), nameof(CanScrub), nameof(HasPosition),
            nameof(PositionText), nameof(LengthText), nameof(QueuePosition), nameof(IsRepeatEnabled), nameof(IsRepeatOne) }) OnPropertyChanged(property);
        RefreshProgress();
    }

    private double VolumeOf(string? zone) => Math.Round((_snapshot.Zones.FirstOrDefault(z => z.Zone == zone)?.Desired?.Volume ?? 0) * 100);
    // Zone Setup opens on the rooms as the server has them, without the ticks left unsaved the last time.
    public void ResetMembership()
    {
        foreach (var choice in Membership) choice.Reset(_snapshot.Rooms.Any(r => r.Client == choice.Client && r.Desired.Zone == SelectedZone));
    }

    // A UPnP speaker ticked together with another room: they would be heard one after the other.
    public bool GroupsUnsynchronized => Membership.Count(c => c.Assigned) > 1 && Membership.Any(c => c is { Assigned: true, Unsynchronized: true });
    private RoomChoice NewRoomChoice(RoomView room)
    {
        var choice = new RoomChoice(room.Client, room.Desired.Zone == SelectedZone) { Name = room.DisplayName };
        choice.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(RoomChoice.Assigned)) OnPropertyChanged(nameof(GroupsUnsynchronized)); };
        if (Artwork is { } pictures) _ = choice.LoadPictureAsync(pictures);
        return choice;
    }
    private RoomVolume NewRoomVolume(string client)
    {
        var row = new RoomVolume(client, _execute);
        if (Artwork is { } pictures) _ = row.LoadPictureAsync(pictures);
        return row;
    }

    // The selected zone's sleep timer: minutes left (0: off), counted down here from the seconds the server
    // answered, so the clocks need not agree.
    public int SleepMinutesLeft { get; private set; }
    public bool IsSleepActive => SleepMinutesLeft > 0;
    public string SleepLabel => IsSleepActive ? Loc.T("Playback.SleepActive", SleepMinutesLeft) : Loc.T("Playback.SleepOff");
    private void RefreshSleep()
    {
        var left = SelectedZone is { } zone && _sleepDeadlines.TryGetValue(zone, out var timer)
            ? (int)Math.Max(0, Math.Ceiling((timer.Seconds - _time.GetElapsedTime(timer.Sampled).TotalSeconds) / 60)) : 0;
        if (left == SleepMinutesLeft) return;
        SleepMinutesLeft = left;
        foreach (var property in new[] { nameof(SleepMinutesLeft), nameof(IsSleepActive), nameof(SleepLabel) }) OnPropertyChanged(property);
    }
    // A tap starts it at 60 minutes; each further tap takes 10 off what is left (57 -> 50), down to off.
    [RelayCommand] private Task Sleep() => SetSleepAsync(IsSleepActive ? (SleepMinutesLeft + 9) / 10 * 10 - 10 : 60);
    [RelayCommand] private Task SleepOff() => IsSleepActive ? SetSleepAsync(0) : Task.CompletedTask;
    private Task SetSleepAsync(int minutes)
    {
        var zone = SelectedZone;
        return _execute(async (api, ct) =>
        {
            if (zone is null) return;
            var timer = await api.SetSleepTimerAsync(zone, minutes, ct);
            ct.ThrowIfCancellationRequested();
            HoldAnswer(zone, "sleep", z => z with { SleepTimer = timer });
            Apply(_served);
        });
    }

    // The zone plays while none of its devices is connected and one sleeps with Wake-on-LAN: the core woke it on
    // play and it rejoins on its own, but nothing is heard until then. Shown at most WakeTimeout, in case it
    // never comes back.
    public static readonly TimeSpan WakeTimeout = TimeSpan.FromSeconds(90);
    private string? _wakingZone;
    private long _wakingSince;
    // The last text stays while the pill fades out.
    public string? WakingText { get; private set; }
    public bool IsWaking { get; private set; }
    private void RefreshWaking()
    {
        var rooms = _snapshot.Rooms.Where(r => r.Desired.Zone == SelectedZone).ToArray();
        var asleep = rooms.Where(r => r.Actual is { Connected: false, PowerState: "sleep" }).ToArray();
        var waiting = SelectedZone is not null && IsPlaying && asleep.Length > 0 && !rooms.Any(r => r.Actual?.Connected == true);
        if (!waiting) _wakingZone = null;
        else if (_wakingZone != SelectedZone) { _wakingZone = SelectedZone; _wakingSince = _time.GetTimestamp(); }
        var text = waiting && _time.GetElapsedTime(_wakingSince) < WakeTimeout
            ? Loc.T("Playback.WakingUp", string.Join(", ", asleep.Select(r => r.DisplayName))) : null;
        if (text is not null && text != WakingText) { WakingText = text; OnPropertyChanged(nameof(WakingText)); }
        if ((text is not null) == IsWaking) return;
        IsWaking = text is not null; OnPropertyChanged(nameof(IsWaking));
    }

    public void RefreshProgress()
    {
        RefreshSleep(); RefreshWaking();
        if (_scrubbing) return;
        var seconds = HasPosition ? Queue!.PositionMs!.Value / 1000d : 0;
        if (HasPosition && Queue?.Transport == QueueTransport.Playing)
            seconds += _time.GetElapsedTime(_positionAt).TotalSeconds;
        ProgressSeconds = TrackLengthSeconds > 0 ? Math.Clamp(seconds, 0, TrackLengthSeconds) : Math.Max(0, seconds);
    }

    public void BeginScrub()
    {
        if (!CanScrub || CommitScrubCommand.IsRunning) return;
        _scrubbing = true; _scrubZone = SelectedZone; _scrubItem = Current?.Id;
        OnPropertyChanged(nameof(PositionText)); OnPropertyChanged(nameof(IsScrubbing));
    }

    public void CancelScrub()
    {
        _scrubbing = false; _scrubZone = null; _scrubItem = null;
        RefreshProgress(); OnPropertyChanged(nameof(PositionText)); OnPropertyChanged(nameof(IsScrubbing));
    }

    [RelayCommand]
    private async Task CommitScrubAsync()
    {
        if (!_scrubbing || _scrubZone != SelectedZone || _scrubItem != Current?.Id || !CanScrub) { CancelScrub(); return; }
        var zone = _scrubZone!; var item = _scrubItem!.Value;
        var positionMs = checked((long)(Math.Clamp(ProgressSeconds, 0, TrackLengthSeconds) * 1000));
        try
        {
            await _execute(async (api, ct) =>
            {
                var response = await api.SeekAsync(zone, item, positionMs, ct);
                QueueState queue;
                try { queue = response?.Deserialize<QueueState>(MultiroomClient.Json) ?? throw new JsonException(); }
                catch (JsonException) { throw new ApiException(System.Net.HttpStatusCode.OK, "invalidResponse", Loc.T("Common.UnexpectedResponse")); }
                ct.ThrowIfCancellationRequested();
                if (SelectedZone == zone && Current?.Id == item && queue.Zone == zone)
                    Apply(_served with { Zones = _served.Zones.Select(z => z.Zone == zone ? z with { Queue = queue } : z).ToArray() });
            });
        }
        finally { CancelScrub(); }
    }

    private void SetMarks(ItemStatus? marks, ItemStatus? likeMarks = null)
    {
        _marks = marks;
        _likeMarks = likeMarks ?? (CurrentLikeItem == CurrentMarkItem ? marks : null);
        foreach (var property in new[] { nameof(CanFavoriteCurrent), nameof(FavoriteSaved), nameof(FavoriteLabel),
            nameof(CanLikeCurrent), nameof(Liked), nameof(LikeLabel) }) OnPropertyChanged(property);
        FavoriteCurrentCommand.NotifyCanExecuteChanged(); LikeCurrentCommand.NotifyCanExecuteChanged();
    }

    public void CancelMarks()
    {
        _markVersion++; _markRead?.Cancel(); _markRead?.Dispose(); _markRead = null;
        SetMarks(null);
    }

    public async Task RefreshMarksAsync(MultiroomClient api, CancellationToken ct)
    {
        _markRead?.Cancel(); _markRead?.Dispose(); _markRead = null;
        var version = ++_markVersion; var item = CurrentMarkItem; var likeItem = CurrentLikeItem;
        if (item is null) return;
        using var read = CancellationTokenSource.CreateLinkedTokenSource(ct); _markRead = read;
        var token = read.Token;
        try
        {
            var items = likeItem is not null && likeItem != item ? new[] { item, likeItem } : new[] { item };
            var statuses = await api.ItemStatusesAsync(items, token);
            token.ThrowIfCancellationRequested();
            if (version != _markVersion || item != CurrentMarkItem || likeItem != CurrentLikeItem) return;
            if (statuses.Count != items.Length || statuses.Where((status, index) => status is null || status.Kind != items[index].Kind ||
                status.ProviderId != items[index].ProviderId || status.ProviderItemId != items[index].ProviderItemId ||
                (status.Liked && status.LikeId is not > 0) || (status.Favorite && status.FavoriteId is not > 0)).Any())
                throw new ApiException(System.Net.HttpStatusCode.OK, "invalidResponse", Loc.T("Common.UnexpectedResponse"));
            SetMarks(statuses[0], likeItem is null ? null : statuses[^1]);
        }
        // Superseded by a newer read: however the cut connection failed (Android: "Socket closed"), it is no error.
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException && token.IsCancellationRequested && !ct.IsCancellationRequested) { }
        finally { if (ReferenceEquals(_markRead, read)) _markRead = null; }
    }

    [RelayCommand(CanExecute = nameof(CanFavoriteCurrent))]
    private Task FavoriteCurrentAsync() => ChangeMarkAsync(favorite: true);

    [RelayCommand(CanExecute = nameof(CanLikeCurrent))]
    private Task LikeCurrentAsync() => ChangeMarkAsync(favorite: false);

    private Task ChangeMarkAsync(bool favorite)
    {
        var track = Current?.Track; var station = Current?.Station; var likeTrack = CurrentLikeTrack;
        var item = CurrentMarkItem; var likeItem = CurrentLikeItem; var marks = favorite ? _marks : _likeMarks;
        if (item is null || marks is null) return Task.CompletedTask;
        return _execute(async (api, ct) =>
        {
            if (favorite)
            {
                if (marks.Favorite) await api.RemoveFavoriteAsync(marks.FavoriteId!.Value, ct);
                else await api.AddFavoriteAsync(track, station, ct);
            }
            else
            {
                if (marks.Liked) await api.RemoveLikeAsync(marks.LikeId!.Value, ct);
                else if (track is not null) await api.AddLikeAsync(track, ct);
                else if (likeTrack is not null) await api.AddRadioLikeAsync(likeTrack, ct);
            }
            if (item == CurrentMarkItem && likeItem == CurrentLikeItem) await RefreshMarksAsync(api, ct);
        });
    }

    private static (string Title, string Subtitle) Describe(ZoneView? zone, QueueItem? item) =>
        (item?.Track?.Title ?? item?.Station?.Name ?? (item?.Item as MediaGroup)?.Title ?? Loc.T("Playback.NothingPlaying"),
         zone?.StreamTitle ?? item?.Item switch
         {
             Track track => string.Join(" · ", new[] { track.Artist, track.Album }.Where(s => !string.IsNullOrEmpty(s))),
             MediaGroup book => string.Join(" · ", new[] { book.Artist, zone?.Queue?.Part is { } part ? Loc.T("Playback.ChapterOf", part.Index + 1, part.Count, part.Title) : null }.Where(s => !string.IsNullOrEmpty(s))),
             _ => Loc.T("Playback.ChooseMusic"),
         });
    private string? NeighbourZone(string direction)
    {
        var zones = SwipeZones;
        var index = zones.IndexOf(SelectedZone ?? "");
        return index < 0 || zones.Count < 2 ? null : zones[(index + (direction == "next" ? 1 : -1) + zones.Count) % zones.Count];
    }
    /// <summary>The track and zone name the bottom bar's carousel shows for the zone a swipe would change to.</summary>
    public (string Title, string Subtitle, string ZoneName, bool Greyed)? PeekZone(string direction)
    {
        if (NeighbourZone(direction) is not { } name) return null;
        var zone = _snapshot.Zones.FirstOrDefault(z => z.Zone == name);
        var (title, subtitle) = Describe(zone, zone?.Queue?.Items.FirstOrDefault(i => i.Id == zone.Queue.Current));
        return (title, subtitle, ZoneNameOf(name), IsGreyed(name));
    }
    [RelayCommand] private void ChangeZone(string direction)
    {
        if (NeighbourZone(direction) is { } next) SelectedZone = next;
    }
    [RelayCommand] private Task PlayPauseAsync()
    {
        var zone = SelectedZone; var action = IsPlaying ? "pause" : "play";
        // The server accepts play with every device off; nothing would be heard, so say why instead. A device in
        // deep sleep is not off: the core wakes it.
        var silent = action == "play" && !_snapshot.Rooms.Any(r => r.Desired.Zone == zone && r.Actual?.CanPlay == true);
        return _execute(async (api, ct) =>
        {
            if (zone is null) return;
            if (silent) throw new ApiException(System.Net.HttpStatusCode.Conflict, "notConnected",
                Loc.T("Playback.NoDeviceConnected", ZoneNameOf(zone)));
            var response = await api.TransportAsync(zone, action, null, ct);
            ct.ThrowIfCancellationRequested();
            // At once, not after the event's refresh: the icon flips as the spinner ends, and does not flip back with
            // a snapshot read before.
            if (QueueOf(zone, response) is { } answered)
            {
                static bool Plays(QueueState queue) => queue.Transport is QueueTransport.Playing or QueueTransport.Starting;
                HoldAnswer(zone, "transport", z => z.Queue is { } queue && Plays(queue) != Plays(answered)
                    ? z with { Queue = queue with { Transport = answered.Transport } } : z);
            }
            ApplyQueue(zone, response);
        });
    }
    private static QueueState? QueueOf(string zone, JsonElement? response)
    {
        try { return response?.Deserialize<QueueState>(MultiroomClient.Json) is { } queue && queue.Zone == zone ? queue : null; }
        catch (JsonException) { return null; }
    }
    private void ApplyQueue(string zone, JsonElement? response)
    {
        if (QueueOf(zone, response) is { } queue && SelectedZone == zone)
            Apply(_served with { Zones = _served.Zones.Select(z => z.Zone == zone ? z with { Queue = queue } : z).ToArray() });
    }
    public Task SetZoneVolumeAsync()
    {
        if (SelectedZone is not { } zone) return Task.CompletedTask;
        if (!_zoneVolumeSends.TryGetValue(zone, out var moved)) _zoneVolumeSends[zone] = moved = new(new(_execute, () => Settled(zone)));
        moved.Wanted = ZoneVolume;
        return moved.Send.SendAsync(() => moved.Wanted, async (volume, api, ct) =>
        {
            var result = await api.SetZoneVolumeAsync(zone, Math.Clamp(volume, 0, 100) / 100, null, ct);
            ct.ThrowIfCancellationRequested();
            Apply(_served with { Zones = _served.Zones.Select(z => z.Zone == zone ? result : z).ToArray() });
        });
    }
    // Sent: the zone's volume is what the server answered, or, refused, what it was.
    private void Settled(string zone)
    {
        _zoneVolumeSends[zone].Wanted = VolumeOf(zone);
        if (zone == SelectedZone) Update();
    }
    [RelayCommand] private Task MuteZoneAsync()
    {
        if (SelectedZone is not { } zone || ZoneSettings?.Muted is not { } muted) return Task.CompletedTask;
        return ChangeZoneAsync(zone, "muted", z => z.Desired is { } desired ? z with { Desired = desired with { Muted = !muted } } : z, async (api, ct) =>
        {
            var result = await api.SetZoneVolumeAsync(zone, null, !muted, ct);
            ct.ThrowIfCancellationRequested();
            Apply(_served with { Zones = _served.Zones.Select(z => z.Zone == zone ? result : z).ToArray() });
        });
    }

    // A transport request (play/pause, previous/next, repeat, shuffle) is under way: the transport buttons wait for it.
    public bool IsTransportPending => PlayPauseCommand.IsRunning || TransportCommand.IsRunning || RepeatCommand.IsRunning || ShuffleCommand.IsRunning;
    private void WatchTransport()
    {
        foreach (var command in new System.ComponentModel.INotifyPropertyChanged[] { PlayPauseCommand, TransportCommand, RepeatCommand, ShuffleCommand })
            command.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(IAsyncRelayCommand.IsRunning)) OnPropertyChanged(nameof(IsTransportPending)); };
    }
    // Previous and next share TransportCommand; this tells their spinners apart.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsPreviousPending)), NotifyPropertyChangedFor(nameof(IsNextPending))] private string? _pendingTransport;
    public bool IsPreviousPending => PendingTransport == "previous";
    public bool IsNextPending => PendingTransport == "next";
    // Previous goes back to the start of the track once more than this of it has played, else to the one before.
    public static readonly TimeSpan RestartAfter = TimeSpan.FromSeconds(5);
    [RelayCommand] private async Task TransportAsync(string action)
    {
        PendingTransport = action;
        // Not in a book: its start is the whole book's; there the server goes back a chapter.
        var zone = SelectedZone;
        var restart = action == "previous" && Current?.Track is not null && ProgressSeconds > RestartAfter.TotalSeconds ? Current?.Id : null;
        try
        {
            await _execute(async (api, ct) =>
            {
                if (zone is null) return;
                if (restart is not { } item) { await api.TransportAsync(zone, action, null, ct); return; }
                var response = await api.SeekAsync(zone, item, 0, ct);
                ct.ThrowIfCancellationRequested();
                // At once, not at the next event: the position jumps back as the button is pressed.
                ApplyQueue(zone, response);
            });
        }
        finally { PendingTransport = null; }
    }
    // Every command takes its zone, item and value as they are when it is given: by the time its request's turn comes,
    // another zone may be selected.
    [RelayCommand] private Task StartItemAsync() => SelectedZone is { } zone && SelectedItem is { } row
        ? _execute((api, ct) => api.TransportAsync(zone, "play", row.Item.Id, ct)) : Task.CompletedTask;
    [RelayCommand] private Task SeekAsync() => SeekToAsync(SelectedItem?.Item ?? Current);
    [RelayCommand] private Task SeekCurrentAsync() => SeekToAsync(Current);
    private Task SeekToAsync(QueueItem? item)
    {
        if (SelectedZone is not { } zone || !IsSeekCandidate(item) || SeekSeconds < 0) return Task.CompletedTask;
        var positionMs = checked((long)(SeekSeconds * 1000));
        return _execute((api, ct) => api.SeekAsync(zone, item!.Id, positionMs, ct));
    }
    [RelayCommand] private Task RepeatAsync()
    {
        if (SelectedZone is not { } zone) return Task.CompletedTask;
        var next = Queue?.Repeat switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off };
        return ChangeZoneAsync(zone, "repeat", z => z.Queue is { } queue ? z with { Queue = queue with { Repeat = next } } : z,
            (api, ct) => api.QueueModeAsync(zone, next, null, ct));
    }
    [RelayCommand] private Task ShuffleAsync()
    {
        if (SelectedZone is not { } zone) return Task.CompletedTask;
        var shuffle = !Shuffle;
        return ChangeZoneAsync(zone, "shuffle", z => z.Queue is { } queue ? z with { Queue = queue with { Shuffle = shuffle } } : z,
            (api, ct) => api.QueueModeAsync(zone, null, shuffle, ct));
    }
    [RelayCommand] private Task RemoveAsync() => SelectedZone is { } zone && SelectedItem is { } row
        ? _execute((api, ct) => api.RemoveQueueAsync(zone, row.Item.Id, ct)) : Task.CompletedTask;
    [RelayCommand] private Task MoveAsync(string direction)
    {
        if (SelectedZone is not { } zone || SelectedItem is not { } row) return Task.CompletedTask;
        var index = Items.IndexOf(row) + (direction == "up" ? -1 : 1);
        return index >= 0 && index < Items.Count ? _execute((api, ct) => api.MoveQueueAsync(zone, row.Item.Id, index, ct)) : Task.CompletedTask;
    }
    // The queue page's Edit: rows marked for deletion by their item id, shown with a check box instead of their
    // number and a grip to move them (QueueView).
    [ObservableProperty, NotifyPropertyChangedFor(nameof(EditLabel))] private bool _isEditing;
    public string EditLabel => Loc.T(IsEditing ? "Common.Done" : "Common.Edit");
    private readonly HashSet<long> _marked = [];
    public event Action? MarksChanged;
    public bool IsMarked(QueueRow row) => _marked.Contains(row.Item.Id);
    public bool HasMarked => _marked.Count > 0;
    public string DeleteMarkedLabel => _marked.Count == 0 ? Loc.T("Common.Delete") : Loc.T("Playback.DeleteCount", _marked.Count);
    private bool AllMarked => Items.Count > 0 && _marked.Count == Items.Count;
    public string MarkAllLabel => Loc.T(AllMarked ? "Playback.MarkNone" : "Playback.MarkAll");
    private void MarksUpdated()
    {
        foreach (var property in new[] { nameof(HasMarked), nameof(DeleteMarkedLabel), nameof(MarkAllLabel) }) OnPropertyChanged(property);
        MarksChanged?.Invoke();
    }
    partial void OnIsEditingChanged(bool value) { _marked.Clear(); MarksUpdated(); }
    [RelayCommand] private void ToggleEdit() => IsEditing = !IsEditing;
    public void ToggleMark(QueueRow row)
    {
        if (!_marked.Remove(row.Item.Id)) _marked.Add(row.Item.Id);
        MarksUpdated();
    }
    [RelayCommand] private void MarkAll()
    {
        var all = !AllMarked;
        _marked.Clear();
        if (all) foreach (var row in Items) _marked.Add(row.Item.Id);
        MarksUpdated();
    }
    // All marked rows in one request.
    [RelayCommand] private Task DeleteMarkedAsync()
    {
        if (SelectedZone is not { } zone || _marked.Count == 0) return Task.CompletedTask;
        var marked = _marked.ToArray();
        return _execute(async (api, ct) =>
        {
            await api.RemoveQueueItemsAsync(zone, marked, ct);
            if (zone == SelectedZone) { _marked.Clear(); MarksUpdated(); }
        });
    }

    // Clear: every row but the playing one, or with the setting (ClearStopsPlaying) every row and the zone stops,
    // after a question (MainView's ClearDialog). One request: the server clears the queue at once.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanClear))] private bool _clearStopsPlaying;
    [ObservableProperty] private bool _isConfirmingClear;
    public int ClearableCount => ClearStopsPlaying ? Items.Count : Items.Count(row => !row.IsCurrent);
    public bool CanClear => ClearableCount > 0;
    public string ClearQuestion => (ClearableCount == 1 ? Loc.T("Playback.ClearOne") : Loc.T("Playback.ClearMany", ClearableCount))
        + (!Items.Any(row => row.IsCurrent) ? "" : Loc.T(ClearStopsPlaying ? "Playback.ClearStops" : "Playback.ClearKeeps"));
    [RelayCommand] private void AskClear()
    {
        OnPropertyChanged(nameof(CanClear)); OnPropertyChanged(nameof(ClearQuestion));
        IsConfirmingClear = CanClear;
    }
    [RelayCommand] private void CancelClear() => IsConfirmingClear = false;
    [RelayCommand] private Task ClearAsync()
    {
        IsConfirmingClear = false;
        if (SelectedZone is not { } zone) return Task.CompletedTask;
        var keepCurrent = !ClearStopsPlaying;
        return _execute((api, ct) => api.ClearQueueAsync(zone, keepCurrent, ct));
    }

    // Save: the queue as a playlist at the top level, named in MainView's SaveDialog. A name in use is said there
    // and offers to replace that playlist.
    [ObservableProperty] private bool _isSavingQueue;
    [ObservableProperty] private string _saveName = "";
    [ObservableProperty] private string _saveError = "";
    [ObservableProperty] private bool _canReplacePlaylist;
    public event Action<Playlist>? QueueSaved;
    partial void OnSaveNameChanged(string value) { SaveError = ""; CanReplacePlaylist = false; }
    [RelayCommand] private void AskSave() { SaveName = ""; SaveError = ""; CanReplacePlaylist = false; IsSavingQueue = !IsEmpty; }
    [RelayCommand] private void CancelSave() => IsSavingQueue = false;
    [RelayCommand] private Task SaveQueueAsync() => SaveQueueAsync(false);
    [RelayCommand] private Task ReplacePlaylistAsync() => SaveQueueAsync(true);
    private Task SaveQueueAsync(bool overwrite)
    {
        var name = SaveName.Trim();
        if (SelectedZone is not { } zone) return Task.CompletedTask;
        if (name.Length == 0) { SaveError = Loc.T("Playback.EnterPlaylistName"); return Task.CompletedTask; }
        return _execute(async (api, ct) =>
        {
            try
            {
                var saved = await api.SaveQueueAsync(zone, name, overwrite, ct);
                IsSavingQueue = false;
                QueueSaved?.Invoke(saved.Playlist);
            }
            catch (ApiException e) when (e.Code == "alreadyExists")
            { SaveError = Loc.T("Playback.PlaylistExists", name); CanReplacePlaylist = true; }
            catch (ApiException e) { SaveError = e.Message; }
        });
    }

    [RelayCommand] private Task MoveToAsync(QueueRowMove? move)
    {
        if (SelectedZone is not { } zone || move is not { Row: { } row } || !Items.Contains(row)) return Task.CompletedTask;
        var to = Math.Clamp(move.Index, 0, Math.Max(0, Items.Count - 1));
        if (Items.IndexOf(row) == to) return Task.CompletedTask;
        return _execute(async (api, ct) =>
        {
            // Shown where it was dropped at once; the queue event that follows renumbers the rows. Another zone's rows
            // may show by now: then only the server moves it.
            var from = Items.IndexOf(row);
            if (from >= 0 && to < Items.Count) Items.Move(from, to);
            try { await api.MoveQueueAsync(zone, row.Item.Id, to, ct); }
            catch { if (from >= 0 && from < Items.Count && Items.IndexOf(row) is var at && at >= 0) Items.Move(at, from); throw; }
        });
    }
    [RelayCommand] private Task SaveMembershipAsync()
    {
        if (SelectedZone is not { } zone) return Task.CompletedTask;
        var clients = Membership.Where(r => r.Assigned).Select(r => r.Client).ToArray();
        return _execute(async (api, ct) =>
        {
            await api.SetClientsAsync(zone, clients, ct);
            if (zone != SelectedZone) return;
            foreach (var row in Membership) row.Dirty = false;
            MembershipSaved?.Invoke();
        });
    }
    // The zone's rooms were saved (the shell closes Zone Setup).
    public event Action? MembershipSaved;
}

// A room's own volume and mute on the volume page.
public sealed partial class RoomVolume : ObservableObject
{
    private readonly Func<Func<MultiroomClient, CancellationToken, Task>, Task> _execute;
    private readonly LatestValue _volumeSend;
    private RoomView? _room;
    private bool _applying;
    private int _muteSends;
    public RoomVolume(string client, Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute)
    {
        Client = client; _name = client; _execute = execute;
        _volumeSend = new(execute, () => { if (_room is { } room) Apply(room); });
    }
    public string Client { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MuteLabel))] private string _name;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(VolumeText))] private double _volume;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MuteLabel))] private bool _muted;
    [ObservableProperty] private bool _connected;
    public string VolumeText => $"{Volume:0}%";
    public string MuteLabel => Loc.T(Muted ? "Playback.Unmute" : "Playback.Mute", Name);
    // The room's own picture, else its art as the web interface shows it.
    private Avalonia.Media.Imaging.Bitmap? _picture;
    public Avalonia.Media.IImage Picture => _picture ?? RoomArt.For(Client);
    public async Task LoadPictureAsync(ArtworkCache pictures)
    {
        if (await RoomArt.PictureAsync(pictures, Client) is not { } picture) return;
        _picture = picture; OnPropertyChanged(nameof(Picture));
    }
    // After the picture was set or removed: its own again, or its art.
    public async Task ReloadPictureAsync(ArtworkCache pictures)
    {
        _picture = await RoomArt.PictureAsync(pictures, Client); OnPropertyChanged(nameof(Picture));
    }
    // The server's state, except what is still being sent from here.
    internal void Apply(RoomView room)
    {
        _room = room; _applying = true;
        Name = room.DisplayName; Connected = room.Actual?.Connected == true;
        if (!_volumeSend.Holding) Volume = Math.Round((room.Desired.Volume ?? 0) * 100);
        if (_muteSends == 0) Muted = room.Desired.Muted == true;
        _applying = false;
    }
    partial void OnVolumeChanged(double value) { if (!_applying) _ = SetVolumeAsync(); }
    // What the server accepted counts as its state until its next snapshot, so nothing jumps back meanwhile; a
    // refused change returns to the state before.
    public Task SetVolumeAsync() => _volumeSend.SendAsync(() => Volume, async (volume, api, ct) =>
    {
        volume = Math.Clamp(volume, 0, 100) / 100;
        await api.SetRoomVolumeAsync(Client, volume, ct);
        if (_room is { } room) _room = room with { Desired = room.Desired with { Volume = volume } };
    });
    [RelayCommand] private async Task ToggleMuteAsync()
    {
        var muted = !Muted;
        _applying = true; Muted = muted; _applying = false;
        _muteSends++;
        try
        {
            await _execute(async (api, ct) =>
            {
                await api.PatchRoomAsync(Client, new(Muted: muted), ct);
                if (_room is { } room) _room = room with { Desired = room.Desired with { Muted = muted } };
            });
        }
        finally { if (_muteSends == 1 && _room is { } room) { _muteSends = 0; Apply(room); _muteSends = 1; } _ = ReleaseMuteAsync(); }
    }
    // A moment after the answer: a snapshot read before the server took it still carries the old mute.
    private async Task ReleaseMuteAsync()
    {
        await Task.Delay(LatestValue.Hold);
        if (--_muteSends == 0 && _room is { } room) Apply(room);
    }
}

// Sends a value being dragged: one request at a time, and once it is answered the newest value if it moved on
// meanwhile, so a slider neither floods the server nor ends on a value it has left. done runs after the last one.
internal sealed class LatestValue(Func<Func<MultiroomClient, CancellationToken, Task>, Task> execute, Action done)
{
    private bool _pending;
    private long? _doneAt;
    public bool Running { get; private set; }
    // While sending and a moment after: a snapshot read before the server took the value still carries the old one,
    // and applied, the slider jumped back and then forward again.
    public static TimeSpan Hold { get; set; } = TimeSpan.FromSeconds(1.5);
    public bool Holding => Running || _doneAt is { } at && Environment.TickCount64 - at < Hold.TotalMilliseconds;
    public async Task SendAsync(Func<double> current, Func<double, MultiroomClient, CancellationToken, Task> send)
    {
        _pending = true;
        if (Running) return;
        Running = true;
        try
        {
            while (_pending)
            {
                _pending = false;
                var value = current();
                await execute((api, ct) => send(value, api, ct));
            }
        }
        // done applies the state as last answered (a refused value returns); snapshots wait out the hold.
        finally { Running = false; done(); _doneAt = Environment.TickCount64; }
    }
}

public sealed partial class RoomChoice(string client, bool assigned) : ObservableObject
{
    public string Client { get; } = client;
    [ObservableProperty] private string _name = client;
    public bool Dirty { get; set; }
    // A UPnP speaker: 1 to 2 s behind the other rooms.
    [ObservableProperty] private bool _unsynchronized;
    // Offline, and such rooms are shown greyed out; it can still be ticked.
    [ObservableProperty] private bool _greyed;
    [ObservableProperty] private bool _assigned = assigned;
    partial void OnAssignedChanged(bool value) => Dirty = true;
    public void Reset(bool assigned) { Assigned = assigned; Dirty = false; }
    private Avalonia.Media.Imaging.Bitmap? _picture;
    public Avalonia.Media.IImage Picture => _picture ?? RoomArt.For(Client);
    public async Task LoadPictureAsync(ArtworkCache pictures)
    {
        if (await RoomArt.PictureAsync(pictures, Client) is not { } picture) return;
        _picture = picture; OnPropertyChanged(nameof(Picture));
    }
}

// A queue row as the web interface shows it: its number (bars while it plays), artwork, two lines and its length.
public sealed record QueueRow(QueueItem Item, bool IsCurrent, int Number)
{
    public string Title => Item.Track?.Title ?? Item.Station?.Name ?? (Item.Item as MediaGroup)?.Title ?? "";
    public string? Artwork => Item.Item.ArtworkId;
    public string Length => MediaLength(Item.Item);

    internal static string MediaLength(MediaItem item)
    {
        if (item is RadioStation)
            return "LIVE";
        var duration = item switch { Track track => track.Duration, MediaGroup group => group.Duration, _ => null };
        if (duration is not { } length)
            return "";
        return length.TotalHours >= 1 ? $"{(long)length.TotalHours}:{length.ToString(@"mm\:ss")}" : length.ToString(@"m\:ss");
    }

    public string Subtitle => Item.Track is { } track ? string.Join(" · ", new[] { track.Artist, track.Album }.Where(t => !string.IsNullOrEmpty(t)))
        : Item.Station is { } station ? string.Join(" · ", new[] { station.Genre, Loc.T("Kind.Radio") }.Where(t => !string.IsNullOrEmpty(t)))
        : (Item.Item as MediaGroup)?.Artist ?? "";
    public bool HasFailure => Item.Failure is not null;
}

public sealed record QueueRowMove(QueueRow Row, int Index);

public sealed record ZoneChoice(string Zone, string Name);
