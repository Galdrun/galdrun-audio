using System.Text.Json;
using System.Text.Json.Serialization;

namespace Multiroom.App.Api;

// Owned wire contracts. No reference to server implementation assemblies.

// Every item a list shows (server phase 40), its picture named by ArtworkId
// (GET artwork/{id}). As a list entry's `item` it carries its kind.
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Track), "track")]
[JsonDerivedType(typeof(Album), "album")]
[JsonDerivedType(typeof(Artist), "artist")]
[JsonDerivedType(typeof(RadioStation), "station")]
[JsonDerivedType(typeof(MediaGroup), "group")]
[JsonDerivedType(typeof(Audiobook), "audiobook")]
[JsonDerivedType(typeof(PlaylistRef), "playlist")]
[JsonDerivedType(typeof(MediaNode), "node")]
public abstract record MediaItem
{
    public string? ArtworkId { get; init; }
}
public sealed record Track(string ProviderId, string ProviderItemId, string Title, string? Artist = null,
    string? Album = null, TimeSpan? Duration = null) : MediaItem;
public sealed record Album(string ProviderId, string ProviderItemId, string Title, string? Artist = null,
    int? Year = null) : MediaItem;
public sealed record Artist(string ProviderId, string ProviderItemId, string Name) : MediaItem;
public sealed record RadioStation(string ProviderId, string ProviderItemId, string Name, string? Genre = null,
    Uri? Homepage = null) : MediaItem;
// A book queued or kept as one item; its parts are the server's.
public sealed record MediaGroup(string Title, string? Artist = null, TimeSpan? Duration = null) : MediaItem;
public sealed record Audiobook(string Reference, string Title, string? Author = null) : MediaItem;
// The history's: a stored playlist, and a provider's node that is no album (a folder), played as a whole.
public sealed record PlaylistRef(long Id, string Name) : MediaItem;
public sealed record MediaNode(string ProviderId, string ProviderItemId, string Title) : MediaItem;
// Playlists are a search's only: playable nodes, opened and queued as nodes.
public sealed record CatalogItems(IReadOnlyList<Track> Tracks, IReadOnlyList<Album> Albums,
    IReadOnlyList<Artist> Artists, IReadOnlyList<RadioStation> Stations, IReadOnlyList<BrowseNode>? Playlists = null);
public enum ProviderState { Ready, Unavailable, AuthRequired, Disabled }
public enum BrowseKind { Folder, Root, Section, Artist, Album, Playlist, Genre, Composer, Year, Stations }
public enum BrowseLayout { List, Grid }
public sealed record BrowseNode(string ProviderId, string NodeId, string Title, string? ArtworkId = null,
    BrowseKind Kind = BrowseKind.Folder, string? Subtitle = null, bool Playable = false, string? Unplayable = null);
public sealed record BrowseLetter(string Letter, int Offset);
public sealed record BrowseSection(string Title, IReadOnlyList<BrowseNode> Nodes, CatalogItems Items,
    BrowseNode? More = null, int? Total = null, BrowseLayout Layout = BrowseLayout.List);
public sealed record BrowsePage(IReadOnlyList<BrowseNode> Nodes, CatalogItems Items, BrowseNode? Node = null,
    int? Total = null, IReadOnlyList<BrowseSection>? Sections = null, IReadOnlyList<string>? Sorts = null,
    string? Sort = null, bool Filterable = false, IReadOnlyList<BrowseLetter>? Letters = null,
    BrowseLayout Layout = BrowseLayout.List);
public sealed record ProviderView(string Id, ProviderState State, string Detail, string? DisplayName = null,
    IReadOnlyList<string>? Capabilities = null, IReadOnlyList<BrowseNode>? Root = null);
public sealed record SearchSource(string Provider, int Tracks, int Albums, int Artists, int Stations, int Playlists = 0);
public sealed record SearchFailure(string Provider, string Error, string Message);
public sealed record SearchResult(string Query, CatalogItems Items, IReadOnlyList<SearchSource> Sources,
    IReadOnlyList<SearchFailure> Failures);
public sealed record ServerStatus(string Version, CoreStatus Core, JsonElement Media, JsonElement Library,
    IReadOnlyList<ProviderView> Providers, JsonElement AddIns, EventStatus Events);
// indexer.progress: counted since the server started. Indexed and Failed grow only for new or changed files;
// Passes when a folder's scan ends; QueueDepth is the folders waiting (not the one being scanned).
public sealed record IndexerStatus(long Scanned, long Indexed, long Failed, int QueueDepth, long Passes);
public sealed record CoreStatus(bool Connected, long Connections, int Zones, int Rooms,
    int QueuedEvents, long DroppedEvents, string? Version = null);
public sealed record EventStatus(int Subscribers, int Held, long Dropped);
public enum RepeatMode { Off, One, All }
public enum QueueTransport { Stopped, Starting, Playing, Paused }
public sealed record QueueItem(long Id, MediaItem Item, string? Failure = null)
{
    [JsonIgnore] public Track? Track => Item as Track;
    [JsonIgnore] public RadioStation? Station => Item as RadioStation;
}
public sealed record NowPlaying(long Item, string SourceId, ulong? TimelineNs = null, ulong? ServerTimeNs = null,
    ulong StartOffsetNs = 0);
public sealed record QueueState(string Zone, IReadOnlyList<QueueItem> Items, RepeatMode Repeat, bool Shuffle,
    QueueTransport Transport, long? Current = null, NowPlaying? NowPlaying = null, long? PositionMs = null,
    long? DurationMs = null, QueuePart? Part = null);
// The part of a book that plays (QueueState.PositionMs and DurationMs are the whole book's): its place from 0, of how many.
public sealed record QueuePart(int Index, int Count, string Title);
public sealed record ZoneDesired(IReadOnlyList<string>? Clients = null, double? Volume = null, bool? Muted = null);
// Zone is the id of every request; Name is what people call it (its rooms' names).
public sealed record ZoneView(string Zone, ZoneDesired? Desired = null, JsonElement? Actual = null,
    QueueState? Queue = null, string? StreamTitle = null, Track? RadioTrack = null, string? Name = null,
    SleepTimerView? SleepTimer = null, AutoFillView? AutoFill = null)
{
    public string DisplayName => string.IsNullOrEmpty(Name) ? Zone : Name;
}
// A zone's AutoFill as far as the app shows it: on or off, a fill running, and why it waits (repeatAll, shuffle,
// nothingAdded), if it does. Absent on a server without AutoFill.
public sealed record AutoFillView(bool Enabled, bool Filling = false, string? Waiting = null);
// A zone's sleep timer: off, or when it ends and the whole seconds left when the server answered.
public sealed record SleepTimerView(bool Active, DateTimeOffset? EndsAt = null, int RemainingSeconds = 0);
public sealed record RoomDesired(string? Zone = null, string? AudioControl = null,
    double? Volume = null, bool? Muted = null, ulong? OutputLatencyMs = null,
    double? EffectiveVolume = null, bool? EffectiveMuted = null, bool Grouped = false,
    JsonElement? Equalizer = null, double? MaxVolumeDb = null);
public sealed record RoomActual(string Client, bool Connected, bool Member, string? Device = null,
    JsonElement? Capabilities = null, string? Zone = null, JsonElement? Settings = null, RoomPlan? Plan = null,
    string? NotReadyReason = null, string? StartDetail = null, JsonElement? Sync = null,
    ulong? BufferedMs = null, JsonElement? Playback = null, ulong? Rejoins = null,
    JsonElement? System = null, ulong? SystemAgeMs = null, JsonElement? AudioDevices = null,
    JsonElement? DriftCorrection = null, string? PowerState = null, JsonElement? VolumeControl = null, string? Address = null,
    uint? BufferMs = null, JsonElement? Health = null, bool? DeepSleep = null, string? WakeOnLan = null, string? LocalSource = null,
    JsonElement? Inputs = null)
{
    // In deep sleep with Wake-on-LAN ("sleep"): the core wakes it to play. "sleepButtonOnly" needs its POWER button.
    [JsonIgnore] public bool CanPlay => Connected || PowerState == "sleep";
}
// DriftActuator: none, resampling or hardwareClock; a bitperfect plan corrected
// through the client's own clock is still bitperfect.
public sealed record RoomPlan(bool BitPerfect, string Reason, JsonElement OutputFormat, bool DriftCorrected,
    JsonElement? SourceFormat = null, string? Description = null, string? DriftActuator = null, JsonElement? Equalizer = null);
// Name is what people call the room (server phase 39); Client stays the key
// of every request.
public sealed record RoomView(string Client, RoomDesired Desired, RoomActual? Actual = null, string? Name = null, string? User = null)
{
    public string DisplayName => string.IsNullOrEmpty(Name) ? Client : Name;
}
// A client the core hears on its network, a room or not (GET clients/discovered). Server is where it says it is
// pointed: "" nowhere, null for a client from before it said. Connected: a room of this core; AttachedHere: pointed
// here, no session (yet). Active is false for one switched off: it has no room and can only be switched on again.
public sealed record DiscoveredClient(string Client, string Address, bool Present, bool Connected,
    string? ClientVersion = null, string? Platform = null, string? Server = null, bool AttachedHere = false,
    string? Name = null, string? Host = null, bool Active = true);
public sealed record DiscoveredClients(IReadOnlyList<DiscoveredClient> Clients, ulong Forgotten);
// A UPnP speaker found on the network; Client is the room it already is.
public sealed record UpnpSpeaker(string Udn, string Name, string? Manufacturer = null, string? Model = null, string? Address = null, string? Client = null);
public sealed record UpnpRoom(string Client, string Udn, string Name);
public sealed record UpnpRooms(bool Supported, IReadOnlyList<UpnpRoom> Rooms, string? Reason = null);
public sealed record NodeReference(string Provider, string Id);
public sealed record AddItems(IReadOnlyList<Track>? Tracks = null, RadioStation? Station = null,
    long? Playlist = null, long? Favorite = null, NodeReference? Node = null, int? Index = null,
    bool Next = false, bool Replace = false);
public sealed record ApiError(string Error, string Message);
public sealed record Playlist(long Id, string Name, int Position, DateTimeOffset Created, int Count, long? Folder = null);
// A folder of playlists (GET playlist-folders); Parent null is the top.
public sealed record PlaylistFolder(long Id, string Name, long? Parent = null);
// One of My stations (GET stations), the folder it lies in (a PlaylistFolder of GET station-folders, null the top), its
// stream URL (without a login, which never leaves the server) and logo URL.
public sealed record StationEntry(RadioStation Station, long? Folder = null, string? StreamUrl = null, string? Logo = null);
// What adding or changing one of My stations sends; null leaves a field out.
public sealed record StationFields(string? Name = null, string? StreamUrl = null, string? Homepage = null, string? Genre = null, string? Logo = null);
// Skipped: queue items the playlist did not take.
public sealed record QueueSaved(Playlist Playlist, int Skipped);
public sealed record PlaylistEntry(long Id, MediaItem Item)
{
    [JsonIgnore] public Track? Track => Item as Track;
    [JsonIgnore] public string Title => Item switch { Track t => t.Title, RadioStation s => s.Name, MediaGroup g => g.Title, _ => "Unknown media" };
    // Who made it, or what it is when nobody did: a station plays live.
    [JsonIgnore] public string Subtitle => Item switch
    {
        Track t => string.Join(" · ", new[] { t.Artist, t.ProviderId }.Where(s => !string.IsNullOrEmpty(s))),
        RadioStation s => string.Join(" · ", new[] { s.Genre, "Radio" }.Where(x => !string.IsNullOrEmpty(x))),
        MediaGroup g => g.Artist ?? "Book",
        _ => ""
    };
}
public sealed record Favorite(long Id, DateTimeOffset Added, MediaItem Item)
{
    [JsonIgnore] public Track? Track => Item as Track;
    [JsonIgnore] public RadioStation? Station => Item as RadioStation;
    public string Title => Item switch { Track t => t.Title, RadioStation s => s.Name, MediaGroup g => g.Title, _ => "Unknown media" };
}
public enum LikeKind { Track, Album, Artist, Station, Audiobook }
public sealed record ItemRef(LikeKind Kind, string ProviderId, string ProviderItemId);
public sealed record ItemStatus(LikeKind Kind, string ProviderId, string ProviderItemId, bool Liked, bool Favorite,
    long? LikeId = null, long? FavoriteId = null);
// Found: for a song liked off the radio, the provider track it was found as.
public sealed record LikedItem(long Id, DateTimeOffset Added, MediaItem Item, FoundTrack? Found = null);
public sealed record FoundTrack(Track Track, bool Close);
// AI proposals (server phase 38): the newest good run's items by kind, each with why; CanPropose: anything can
// make new ones (today only an AI).
public enum ProposalRunState { Running, Ok, Partial, Failed }
public sealed record ProposalRun(long Id, ProposalRunState State);
public sealed record ProposalItem(long Id, MediaItem Item, string? Reason = null);
public sealed record ProposalsView(bool CanPropose, IReadOnlyList<ProposalItem> Tracks, IReadOnlyList<ProposalItem> Albums,
    IReadOnlyList<ProposalItem> Artists, IReadOnlyList<ProposalItem> Audiobooks, string? Reason = null, ProposalRun? Run = null);
public sealed record PlayedItem(long Id, string Zone, MediaItem Item, DateTimeOffset Played);
public sealed record HistoryImported(int Added);
public sealed record HistoryPage(IReadOnlyList<PlayedItem> Items, int Offset, int Total);
public sealed record RecommendationSource(string AddIn, double Score, string Reason);
public sealed record RecommendedTrack(Track Track, double Score, IReadOnlyList<RecommendationSource> Sources)
{
    public string Explanation => string.Join("\n", Sources.Select(s => $"{s.AddIn}: {s.Reason}"));
}
public sealed record RecommendationCount(string AddIn, int Tracks);
public sealed record AddInFailure(string AddIn, string Error, string Message);
public sealed record RecommendationAnswer(IReadOnlyList<RecommendedTrack> Items,
    IReadOnlyList<RecommendationCount> Sources, IReadOnlyList<AddInFailure> Failures);
public enum AudioControl { BitPerfect, Auto }
// How a corrected room is kept in step; the room's client keeps the setting.
public enum DriftCorrection { Resampling, HardwareClock, Auto }
public sealed record RoomPatch(AudioControl? AudioControl = null,
    ulong? OutputLatencyMs = null, double? Volume = null, bool? Muted = null, string? Name = null,
    DriftCorrection? DriftCorrection = null, string? AudioDeviceId = null, uint? BufferMs = null,
    string? VolumeControl = null, bool? Normalization = null, double? MaxVolumeDb = null, string? User = null,
    JsonElement? Equalizer = null);

// A timed play (GET timed-plays): a playlist started and stopped in some rooms by a weekly schedule. Its blocks are
// minutes of the server's local day (End 1440 is midnight); Run is set while it plays what it started.
public sealed record TimedPlayBlock(DayOfWeek Day, int Start, int End, bool Enabled = true, bool Resume = true,
    bool OverrideVolume = false, double Volume = 0.3);
public sealed record TimedPlayDefinition(string Name, bool Enabled = true, IReadOnlyList<string>? Rooms = null, long? Playlist = null,
    double Volume = 0.3, bool AutoFill = false, bool Shuffle = false, RepeatMode Repeat = RepeatMode.Off,
    int FadeInSeconds = 3, int FadeOutSeconds = 3, IReadOnlyList<TimedPlayBlock>? Blocks = null);
public sealed record TimedPlayRun(string Zone);
public sealed record TimedPlay(long Id, TimedPlayDefinition Definition, TimedPlayRun? Run = null);
