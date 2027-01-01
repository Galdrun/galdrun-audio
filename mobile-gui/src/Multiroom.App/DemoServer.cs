using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Multiroom.App.Api;

namespace Multiroom.App;

// The demo: a made-up home inside the app, answering the requests a Galdrun server would (docs/agents/mobile-gui.md).
// Nothing leaves the phone and nothing sounds. Everything is kept in memory and gone with it. What needs a real server
// (updates, backups, sign-ins, devices) is refused with "Not available in the demo".
public sealed class DemoServer : HttpMessageHandler
{
    public const string Address = "http://demo";
    private static JsonSerializerOptions Json => MultiroomClient.Json;

    private sealed class Room(string client, string name, string zone, double volume, bool connected = true)
    {
        public string Client { get; } = client;
        public string Name = name, Zone = zone;
        public double Level = volume; // Below 0 when its zone was turned down further than it could go: it comes back from there.
        public double Volume => Math.Max(Level, 0);
        public bool Connected { get; } = connected;
        public bool Muted;
        public string Power = "on", AudioControl = "auto", VolumeControl = "auto", DriftCorrection = "auto";
        public bool Normalization, LedsOff;
        public int StandbyAfterSeconds = 1200;
        public ulong OutputLatencyMs;
        public uint BufferMs = 2500;
        public double? MaxVolumeDb;
        public string? User;
        public JsonElement? Equalizer;
        public (byte[] Bytes, string Type)? Picture;
    }
    private sealed class Zone(string id)
    {
        public string Id { get; } = id;
        public bool Muted, Shuffle, AutoFill;
        public RepeatMode Repeat;
        public QueueTransport Transport = QueueTransport.Stopped;
        public readonly List<QueueItem> Items = [];
        public long? Current;
        public DateTimeOffset? SleepEnds;
        private double _positionMs;
        private long _since;
        public double PositionMs
        {
            get => _positionMs + (Transport == QueueTransport.Playing ? Stopwatch.GetElapsedTime(_since).TotalMilliseconds : 0);
            set { _positionMs = value; _since = Stopwatch.GetTimestamp(); }
        }
        public int Index => Items.FindIndex(i => i.Id == Current);
        public double? LengthMs => Index is >= 0 and var at && Items[at].Track?.Duration is { } length ? length.TotalMilliseconds : null;
    }
    private sealed class List(Playlist playlist) { public Playlist Playlist = playlist; public List<PlaylistEntry> Entries = []; }
    private sealed class Chat(string id, string title) { public string Id = id, Title = title; public DateTimeOffset Updated = DateTimeOffset.Now; public List<(string Text, string Reply)> Turns = []; }

    private readonly Lock _lock = new();
    private readonly Timer _clock;
    private Pipe? _events;
    private long _id = 1000;
    private readonly List<Room> _rooms;
    private readonly List<Zone> _zones;
    private readonly List<List> _playlists = [];
    private readonly List<PlaylistFolder> _playlistFolders = [], _stationFolders = [];
    private readonly List<StationEntry> _stations = [.. DemoMusic.Stations.Select(s => new StationEntry(s))];
    private readonly List<Favorite> _favorites = [];
    private readonly List<LikedItem> _likes = [];
    private readonly List<PlayedItem> _played = [];
    private readonly List<TimedPlay> _timedPlays = [];
    private readonly List<Chat> _chats = [];
    private readonly List<(string Name, DateTimeOffset Added)> _users = [("Alex", DateTimeOffset.Now.AddDays(-40)), ("Kim", DateTimeOffset.Now.AddDays(-12))];
    private readonly Dictionary<string, JsonObject> _settings = Settings();
    private readonly JsonArray _profiles =
    [
        Parse("""{"name":"Flat","builtIn":true,"preampDb":0,"bands":[{"type":"peak","frequencyHz":60,"q":1,"gainDb":0},{"type":"peak","frequencyHz":1000,"q":1,"gainDb":0},{"type":"peak","frequencyHz":8000,"q":1,"gainDb":0}]}"""),
        Parse("""{"name":"Bass Boost","builtIn":true,"preampDb":-5,"bands":[{"type":"peak","frequencyHz":60,"q":1,"gainDb":5},{"type":"peak","frequencyHz":1000,"q":1,"gainDb":0},{"type":"peak","frequencyHz":8000,"q":1,"gainDb":0}]}"""),
    ];

    public DemoServer()
    {
        // The ids are picked so that each room gets its kind of picture (RoomArt).
        _rooms =
        [
            new("demo-living-2", Loc.T("Demo.Living"), "zone-1", .45), new("demo-kitchen-1", Loc.T("Demo.Kitchen"), "zone-1", .3),
            new("demo-bedroom-2", Loc.T("Demo.Bedroom"), "zone-2", .25), new("demo-bath-6", Loc.T("Demo.Bath"), "zone-3", .35),
            new("demo-terrace-4", Loc.T("Demo.Terrace"), "zone-4", .5, connected: false),
        ];
        _zones = [new("zone-1"), new("zone-2"), new("zone-3"), new("zone-4")];
        Add(_zones[0], DemoMusic.Albums[0].Tracks.Concat(DemoMusic.Albums[3].Tracks), 0);
        Start(_zones[0], _zones[0].Items[1].Id, 48_000);
        Add(_zones[1], DemoMusic.Albums[5].Tracks, 0);
        _zones[1].Current = _zones[1].Items[0].Id; _zones[1].Transport = QueueTransport.Paused; _zones[1].PositionMs = 63_000;
        Add(_zones[2], [DemoMusic.Stations[0]], 0);
        _zones[2].Current = _zones[2].Items[0].Id;

        List Listed(string name, params int[] tracks)
        {
            var list = new List(new Playlist(++_id, name, _playlists.Count, DateTimeOffset.Now.AddDays(-30), 0));
            list.Entries.AddRange(tracks.Select(t => new PlaylistEntry(++_id, DemoMusic.Tracks[t])));
            _playlists.Add(list);
            return list;
        }
        var breakfast = Listed(Loc.T("Demo.PlaylistBreakfast"), 0, 20, 6, 11, 22, 3);
        Listed(Loc.T("Demo.PlaylistEvening"), 15, 27, 12, 18, 29);
        _playlistFolders.Add(new(++_id, Loc.T("Demo.Folder")));
        var party = Listed(Loc.T("Demo.PlaylistParty"), 5, 16, 1, 8, 17, 23, 9);
        party.Playlist = party.Playlist with { Folder = _playlistFolders[0].Id };
        foreach (var item in new MediaItem[] { DemoMusic.Albums[1].Album, DemoMusic.Tracks[16], DemoMusic.Stations[1], DemoMusic.Tracks[22] })
            _favorites.Add(new(++_id, DateTimeOffset.Now, item));
        foreach (var item in new MediaItem[] { DemoMusic.Tracks[1], DemoMusic.Tracks[13], DemoMusic.Albums[4].Album, DemoMusic.Tracks[25] })
            _likes.Add(new(++_id, DateTimeOffset.Now, item));
        for (var i = 0; i < 6; i++) _played.Insert(0, new(++_id, "zone-1", DemoMusic.Tracks[i * 7 % 30], DateTimeOffset.Now.AddHours(i - 8)));
        _timedPlays.Add(new(++_id, new(Loc.T("Demo.TimedPlay"), true, ["demo-bedroom-2"], breakfast.Playlist.Id, .2,
            Blocks: [.. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }.Select(d => new TimedPlayBlock(d, 390, 450))])));
        _clock = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();
    private static Dictionary<string, JsonObject> Settings() => new()
    {
        ["settings/playback"] = Parse("""{"groupBooks":true,"resumeBooks":true,"findRadioLikes":true,"sleepFadeSeconds":30}"""),
        ["settings/logging"] = Parse("""{"level":"info","saved":true,"levels":["error","warn","info","debug"]}"""),
        ["core/audio"] = Parse("""
            {"audio":{"maxSampleRate":384000,"maxChannels":2,"packetDurationMs":20,"memoryLimitMb":128,"targetBufferMs":1500,"minimumStartBufferMs":1000,
            "clientReadyTimeoutMs":5000,"startDelayMs":1000,"seekFlushLeadMs":100,"seekFillLeadMs":150,"driftWindowMs":20000,"correctionLimitPpm":200,
            "convergenceLimitPpm":500,"resampler":"soxr","audioControl":"auto","dither":"off","pauseDelayMs":100},
            "live":["startDelayMs","pauseDelayMs","minimumStartBufferMs","clientReadyTimeoutMs","seekFlushLeadMs","seekFillLeadMs","memoryLimitMb"],
            "memoryLimit":{"mb":128,"minMb":16,"usedMb":24,"maxMb":2048},"resamplers":["r8brain","soxr"],
            "restart":["maxSampleRate","maxChannels","packetDurationMs","targetBufferMs","driftWindowMs","correctionLimitPpm","convergenceLimitPpm","audioControl","dither"],
            "restartPending":[]}
            """),
        ["artwork"] = Parse("""{"musicBrainz":{"enabled":true},"fanartTv":{"enabled":false,"hasKey":false},"progress":{"enriched":9,"failed":0,"pending":0},"store":{"images":9,"bytes":4194304,"notFound":0}}"""),
        ["ai/settings"] = Parse("""
            {"defaultProvider":"demo","defaultModel":"","disabledProviders":[],"agent":{"maxToolCalls":40,"timeoutSeconds":120,"tokenBudget":200000,"maxConcurrent":2},
            "reasoning":{"agent":"default","suggestions":"default"},"webLookup":"off",
            "proposals":{"enabled":true,"request":"","intervalHours":24,"debounceMinutes":10,"maxRunsPerDay":4,"tracks":25,"albums":10,"artists":10,"audiobooks":5,"keep":200}}
            """),
    };

    // --- Requests -----------------------------------------------------------------------------------------------
    private static ApiException NotAvailable() => new(HttpStatusCode.ServiceUnavailable, "demo", Loc.T("Demo.NotAvailable"));
    private static ApiException Missing() => new(HttpStatusCode.NotFound, "notFound", "This item no longer exists. Refresh the page.");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is { } content ? await content.ReadAsByteArrayAsync(ct).ConfigureAwait(false) : [];
        return await Task.Run(() => Answer(request, body), ct).ConfigureAwait(false);
    }

    private HttpResponseMessage Answer(HttpRequestMessage request, byte[] body)
    {
        var path = request.RequestUri!.AbsolutePath["/api/v1/".Length..];
        var parts = path.Split('/').Select(Uri.UnescapeDataString).ToArray();
        var query = request.RequestUri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(q => q.Split('=', 2))
            .ToDictionary(q => q[0], q => Uri.UnescapeDataString(q.ElementAtOrDefault(1) ?? ""));
        if (path == "events") return Events();
        if (parts is ["artwork", var artwork] && request.Method == HttpMethod.Get)
            return Picture(DemoMusic.Cover(artwork, ArtworkCache.Sizes.FirstOrDefault(s => s.Name == query.GetValueOrDefault("size")) is { Pixels: > 0 } size ? size.Pixels : 768)
                ?? throw Missing(), "image/png");
        lock (_lock)
        {
            if (parts is ["rooms", var client, "image"]) return Image(Find(client), request, body);
            var answer = request.Method == HttpMethod.Get ? Read(path, parts, query)
                : Write(request.Method.Method, path, parts, query, body.Length > 0 ? JsonSerializer.Deserialize<JsonElement>(body, Json) : default);
            return answer is null ? new(HttpStatusCode.NoContent) : new(HttpStatusCode.OK) { Content = JsonContent.Create(answer, answer.GetType(), options: Json) };
        }
    }

    private static HttpResponseMessage Picture(byte[] bytes, string type)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new(type);
        return new(HttpStatusCode.OK) { Content = content };
    }
    private static HttpResponseMessage Image(Room room, HttpRequestMessage request, byte[] body)
    {
        if (request.Method == HttpMethod.Get) return room.Picture is { } picture ? Picture(picture.Bytes, picture.Type) : throw Missing();
        room.Picture = request.Method == HttpMethod.Put ? (body, request.Content!.Headers.ContentType?.MediaType ?? "image/jpeg") : null;
        return new(HttpStatusCode.NoContent);
    }

    private object Read(string path, string[] parts, Dictionary<string, string> query)
    {
        if (_settings.TryGetValue(path, out var settings)) return settings;
        switch (parts)
        {
            case ["status"]: return new
            {
                version = Version, core = new CoreStatus(true, 1, _zones.Count, _rooms.Count, 0, 0, Version), media = new { }, addIns = new { },
                library = new { indexer = new IndexerStatus(DemoMusic.Tracks.Count, 0, 0, 0, 1) }, providers = Providers(), events = new EventStatus(1, 0, 0),
            };
            case ["providers"]: return Providers();
            case ["providers", DemoMusic.Library, "browse"]: return BrowseLibrary(query);
            case ["providers", DemoMusic.Radio, "browse"]:
                return Page(query, [.. _stations.Select(s => s.Station)], s => s.Name, (_, stations) => Items(stations: stations));
            case ["search"]: return Search(query);
            case ["zones"]: return _zones.Select(View).ToArray();
            case ["rooms"]: return _rooms.Select(View).ToArray();
            case ["rooms", var client, "leds"]: return new { supported = true, off = Find(client).LedsOff };
            case ["rooms", var client, "power"]: return Power(Find(client));
            case ["rooms", var client, "update"]: return Update(Find(client));
            case ["playlists"]: return _playlists.Select(p => p.Playlist with { Count = p.Entries.Count }).ToArray();
            case ["playlists", var id, "entries"]: return PlaylistOf(id).Entries;
            case ["playlist-folders"]: return _playlistFolders;
            case ["stations"]: return _stations;
            case ["station-folders"]: return _stationFolders;
            case ["favorites"]: return _favorites;
            case ["likes"]: return _likes;
            case ["history"]: return new HistoryPage([.. _played.Take(int.Parse(query.GetValueOrDefault("limit", "50")))], 0, _played.Count);
            case ["timed-plays"]: return _timedPlays;
            case ["users"]: return _users.Select(u => new { name = u.Name, added = u.Added }).ToArray();
            case ["equalizer", "profiles"]: return _profiles;
            case ["ai", "proposals"]:
                ProposalItem Proposed(MediaItem item, int i) => new(i + 1, item, Loc.T("Demo.Reason"));
                return new
                {
                    canPropose = true, run = new { id = 1, state = ProposalRunState.Ok, finished = DateTimeOffset.Now },
                    tracks = new[] { 4, 9, 14, 19, 24 }.Select(t => Proposed(DemoMusic.Tracks[t], t)), albums = new[] { 2, 5 }.Select(a => Proposed(DemoMusic.Albums[a].Album, 40 + a)),
                    artists = DemoMusic.Artists.Take(3).Select((a, i) => Proposed(a, 50 + i)), audiobooks = Array.Empty<ProposalItem>(),
                };
            case ["ai", "providers"]: return new[]
            {
                new
                {
                    id = "demo", displayName = Loc.T("Demo.Ai"), authMethods = new[] { "apiKey" }, configured = true, hasKey = true, hasToken = false, origin = "config",
                    enabled = !_settings["ai/settings"]["disabledProviders"]!.AsArray().Any(p => p!.GetValue<string>() == "demo"),
                    capabilities = Array.Empty<string>(), baseUrlFixed = false, serviceTiers = Array.Empty<string>(),
                },
            };
            case ["ai", "providers", "demo", "models"]: return new[] { new { id = "demo", displayName = Loc.T("Demo.Ai") } };
            case ["ai", "chats"]: return _chats.Select(c => new { id = c.Id, title = c.Title, updated = c.Updated, turns = c.Turns.Count }).ToArray();
            case ["ai", "chats", var id]: return new { id, turns = (_chats.Find(c => c.Id == id) ?? throw Missing()).Turns.Select(t => new { text = t.Text, reply = t.Reply }) };
            case ["library", "folders"]: return new[]
                { new { id = "1", type = "local", path = "/demo/music", enabled = true, state = "ready", scanned = DemoMusic.Tracks.Count, indexed = 0, failed = 0, lastPass = DateTimeOffset.Now } };
            case ["cores"]: return new { configured = "demo:4713", connected = "demo:4713", cores = new[] { new { coreId = "demo-core", host = "demo", controlPort = 4713, version = Version } } };
            case ["server"]: return new { name = "Galdrun Demo" };
            case ["server", "update"]: return new { version = Version, coreVersion = Version, supported = true, latest = "v" + Version, available = false, updating = false };
            case ["clients", "updates"]: return _rooms.Where(r => r.Connected).Select(Update).ToArray();
            case ["clients", "discovered"]:
                return new DiscoveredClients([.. _rooms.Where(r => r.Connected).Select(r => new DiscoveredClient(r.Client, "demo", true, true, Version, "linux-armv8", "demo:4711", true, r.Name, "galdrun-demo"))], 0);
            case ["upnp", "rooms"]: return new UpnpRooms(false, []);
            case ["backup", "parts"]: return new
                { parts = new[] { "playlists", "favorites", "settings" }.Select(id => new { id, group = "server", secret = false }), canRestart = false, importPending = false };
            default: throw NotAvailable();
        }
    }

    private object? Write(string method, string path, string[] parts, Dictionary<string, string> query, JsonElement body)
    {
        var answer = Change(method, path, parts, query, body);
        Emit(parts[0] switch
        {
            "zones" => "queue.changed", "rooms" => "room.changed", "likes" => "like.changed", "favorites" => "favorite.changed",
            "timed-plays" => "timedPlay.changed", "ai" when parts[1] == "proposals" => "proposals.changed", _ => "demo.changed",
        });
        return answer;
    }
    private object? Change(string method, string path, string[] parts, Dictionary<string, string> query, JsonElement body)
    {
        if (method is "PATCH" or "PUT" && _settings.TryGetValue(path, out var settings))
        {
            foreach (var (name, value) in JsonObject.Create(body)!)
                // The core's values are in its "audio"; a picture source is switched by its name.
                if (path == "core/audio") settings["audio"]![name] = value?.DeepClone();
                else if (path == "artwork") settings[name]!["enabled"] = value?.DeepClone();
                else Merge(settings, name, value);
            return settings;
        }
        switch (method, parts)
        {
            case ("PUT", ["core", "resampler"]): _settings["core/audio"]["audio"]!["resampler"] = body.GetProperty("resampler").GetString(); return null;
            case (_, ["zones", var zone, .. var rest]): return ChangeZone(method, ZoneOf(zone), rest, body);
            case ("PATCH", ["rooms", var client]): return ChangeRoom(Find(client), body);
            case ("PATCH", ["rooms", var client, "leds"]):
                var leds = Find(client); leds.LedsOff = ClientRow.Flag(body, "off") ?? leds.LedsOff; return new { supported = true, off = leds.LedsOff };
            case ("PATCH", ["rooms", var client, "power"]):
                var power = Find(client); power.StandbyAfterSeconds = (int)(ClientRow.Number(body, "standbyAfterSeconds") ?? power.StandbyAfterSeconds); return Power(power);
            case ("POST", ["rooms", var client, "power"]):
                var switched = Find(client);
                if (!switched.Connected) throw NotAvailable();
                switched.Power = ClientRow.Text(body, "action") switch { "standbyOff" => "on", "toggleStandby" when switched.Power != "on" => "on", "deepSleep" => throw NotAvailable(), _ => "standbyManual" };
                return Power(switched);
            case (_, ["playlists", ..] or ["playlist-folders", ..]): return ChangePlaylists(method, parts, body);
            case ("POST", ["stations"]):
                var station = new RadioStation(DemoMusic.Radio, $"station:{++_id}", body.GetProperty("name").GetString()!, ClientRow.Text(body, "genre"));
                _stations.Add(new(station, FolderOf(body, "folder"))); return station;
            case ("PATCH", ["stations", var id]):
                var at = _stations.FindIndex(s => s.Station.ProviderItemId == id); if (at < 0) throw Missing();
                var changed = _stations[at];
                if (ClientRow.Number(body, "folder") is not null) changed = changed with { Folder = FolderOf(body, "folder") };
                return _stations[at] = changed with { Station = changed.Station with { Name = ClientRow.Text(body, "name") ?? changed.Station.Name, Genre = ClientRow.Text(body, "genre") ?? changed.Station.Genre } };
            case ("DELETE", ["stations", var id]): _stations.RemoveAll(s => s.Station.ProviderItemId == id); return null;
            case (_, ["station-folders", ..]):
                var removed = ChangeFolders(_stationFolders, method, parts, body, out var folder);
                if (removed is { } gone) for (var i = 0; i < _stations.Count; i++) if (_stations[i].Folder == gone.Id) _stations[i] = _stations[i] with { Folder = gone.Parent };
                return folder;
            case ("POST", ["favorites"]): var favorite = new Favorite(++_id, DateTimeOffset.Now, Marked(body)); _favorites.Insert(0, favorite); return favorite;
            case ("DELETE", ["favorites", var id]): _favorites.RemoveAll(f => $"{f.Id}" == id); return null;
            case ("POST", ["likes"]): var like = new LikedItem(++_id, DateTimeOffset.Now, Marked(body)); _likes.Add(like); return like;
            case ("DELETE", ["likes", var id]): _likes.RemoveAll(l => $"{l.Id}" == id); return null;
            case ("POST", ["items", "status"]): return body.GetProperty("items").Deserialize<ItemRef[]>(Json)!.Select(Status).ToArray();
            case ("POST", ["recommendations"]):
                return new RecommendationAnswer([.. Shuffled(DemoMusic.Tracks).Take(8).Select(t => new RecommendedTrack(t, .5, [new("demo", .5, Loc.T("Demo.Reason"))]))], [new("demo", 8)], []);
            case ("POST", ["timed-plays"]): var timed = new TimedPlay(++_id, body.Deserialize<TimedPlayDefinition>(Json)!); _timedPlays.Add(timed); return timed;
            case ("PUT", ["timed-plays", var id]):
                var place = _timedPlays.FindIndex(t => $"{t.Id}" == id); if (place < 0) throw Missing();
                return _timedPlays[place] = _timedPlays[place] with { Definition = body.Deserialize<TimedPlayDefinition>(Json)! };
            case ("DELETE", ["timed-plays", var id]): _timedPlays.RemoveAll(t => $"{t.Id}" == id); return null;
            case ("POST", ["users"]): _users.Add((body.GetProperty("name").GetString()!, DateTimeOffset.Now)); return null;
            case ("DELETE", ["users", var name]): _users.RemoveAll(u => u.Name == name); return null;
            case ("PUT", ["equalizer", "profiles", var name]):
                var profile = JsonObject.Create(body)!; profile["name"] = name; profile["builtIn"] = false;
                foreach (var old in _profiles.Where(p => p!["name"]!.GetValue<string>() == name).ToArray()) _profiles.Remove(old);
                _profiles.Add(profile); return null;
            case ("POST", ["ai", "proposals", "refresh"]): return new { id = 1, state = ProposalRunState.Ok, finished = DateTimeOffset.Now };
            case ("POST", ["ai", "commands"]): return Command(body);
            case ("POST", ["ai", "commands", _, "cancel"]): return null;
            case ("DELETE", ["ai", "chats", var id]): _chats.RemoveAll(c => c.Id == id); return null;
            default: throw NotAvailable();
        }
    }
    private static void Merge(JsonObject into, string name, JsonNode? value)
    {
        if (value is JsonObject part && into[name] is JsonObject existing) foreach (var (key, inner) in part) Merge(existing, key, inner);
        else into[name] = value?.DeepClone();
    }

    // --- Zones and rooms ----------------------------------------------------------------------------------------
    private static string Version => "0.2.0";
    private Room Find(string client) => _rooms.Find(r => r.Client == client) ?? throw Missing();
    private Zone ZoneOf(string id) => _zones.Find(z => z.Id == id) ?? throw Missing();
    private IEnumerable<Room> RoomsOf(Zone zone) => _rooms.Where(r => r.Zone == zone.Id);
    private double Loudest(Zone zone) => RoomsOf(zone).Max(r => r.Level);

    private QueueState Queue(Zone zone) => new(zone.Id, [.. zone.Items], zone.Repeat, zone.Shuffle, zone.Transport, zone.Current,
        PositionMs: zone.Current is null ? null : (long)zone.PositionMs, DurationMs: (long?)zone.LengthMs);
    private ZoneView View(Zone zone) => new(zone.Id, new([.. RoomsOf(zone).Select(r => r.Client)], Math.Max(Loudest(zone), 0), zone.Muted), Queue: Queue(zone),
        StreamTitle: zone.Transport == QueueTransport.Playing && zone.Index is >= 0 and var at && zone.Items[at].Station is not null ? Loc.T("Demo.OnAir") : null,
        Name: string.Join(" + ", RoomsOf(zone).Select(r => r.Name)), SleepTimer: Sleep(zone), AutoFill: new(zone.AutoFill));
    private static SleepTimerView Sleep(Zone zone) => zone.SleepEnds is { } end
        ? new(true, end, Math.Max(0, (int)(end - DateTimeOffset.Now).TotalSeconds)) : new(false);
    private RoomView View(Room room)
    {
        var zone = ZoneOf(room.Zone);
        var desired = new RoomDesired(room.Zone, room.AudioControl, room.Volume, room.Muted, room.OutputLatencyMs, room.Volume, room.Muted || zone.Muted,
            RoomsOf(zone).Count() > 1, room.Equalizer, room.MaxVolumeDb);
        JsonElement Of(object value) => JsonSerializer.SerializeToElement(value, Json);
        var playing = zone.Transport == QueueTransport.Playing && room.Connected;
        var format = Of(new { sampleRate = 44100, channels = 2, sampleType = "int16" });
        return new(room.Client, desired, !room.Connected ? new(room.Client, false, false) : new(room.Client, true, playing, "DAC",
            Of(new
            {
                formats = new[] { 44100, 48000, 96000 }.Select(rate => new { sampleRate = rate, channels = 2, sampleType = "int24" }), preferredSampleRate = 48000,
                hardwareVolume = new { available = true, control = "Digital", steps = 207, minDb = -103.5, maxDb = 0, hasMute = true },
                accessMode = "exclusive", hardwareClock = new { available = false },
            }), room.Zone, Of(new { audioControl = room.AudioControl, volume = room.Volume, muted = room.Muted, outputLatencyMs = room.OutputLatencyMs }),
            playing ? new(true, "", format, false, format) : null, Sync: playing ? Of(new { driftPpm = 1.8, offsetUs = 12, appliedPpm = 0 }) : null, BufferedMs: playing ? 1480ul : 0ul,
            Playback: Of(new { underruns = 0 }), Rejoins: 0,
            System: Of(new
            {
                cpuPercent = 1.2, systemCpuPercent = 6.5, memoryBytes = 18L << 20, systemMemoryTotalBytes = 1L << 30, systemMemoryAvailableBytes = 700L << 20, temperatureC = 44,
                uptimeMs = 86_400_000, systemUptimeMs = 90_000_000, machineModel = "Raspberry Pi", cpuArchitecture = "aarch64", cpuCores = 4, cpuMhz = 1400, networkLink = "ethernet",
            }),
            AudioDevices: Of(new { configured = "", selected = "dac", devices = new[] { new { id = "dac", name = "DAC", isDefault = true } } }),
            DriftCorrection: Of(new { requested = true, active = playing, mode = room.DriftCorrection, actuator = "none", hardwareClockAvailable = false }), PowerState: room.Power,
            VolumeControl: Of(new { configured = room.VolumeControl, effective = room.VolumeControl == "auto" ? "hardware" : room.VolumeControl, normalization = room.Normalization }),
            Address: "demo", BufferMs: room.BufferMs), room.Name, room.User);
    }
    private static object Power(Room room) => room.Connected ? new { supported = true, state = room.Power, deepSleep = false, standbyAfterSeconds = room.StandbyAfterSeconds } : throw NotAvailable();
    private static object Update(Room room) => new { client = room.Client, version = Version, supported = true, latest = "v" + Version, available = false, updating = false };

    private RoomView ChangeRoom(Room room, JsonElement body)
    {
        var patch = body.Deserialize<RoomPatch>(Json)!;
        room.Level = patch.Volume ?? room.Level; room.Muted = patch.Muted ?? room.Muted;
        room.Name = patch.Name is { Length: > 0 } name ? name : room.Name; room.User = patch.User ?? room.User;
        room.AudioControl = ClientRow.Text(body, "audioControl") ?? room.AudioControl; room.VolumeControl = patch.VolumeControl ?? room.VolumeControl;
        room.DriftCorrection = ClientRow.Text(body, "driftCorrection") ?? room.DriftCorrection; room.Normalization = patch.Normalization ?? room.Normalization;
        room.OutputLatencyMs = patch.OutputLatencyMs ?? room.OutputLatencyMs; room.BufferMs = patch.BufferMs ?? room.BufferMs;
        room.MaxVolumeDb = patch.MaxVolumeDb ?? room.MaxVolumeDb; room.Equalizer = patch.Equalizer?.Clone() ?? room.Equalizer;
        return View(room);
    }

    private object? ChangeZone(string method, Zone zone, string[] rest, JsonElement body)
    {
        switch (method, rest)
        {
            case ("PATCH", []):
                // As on a server: a zone is as loud as its loudest room, and setting it moves every room by the same.
                if (ClientRow.Number(body, "volume") is { } volume) { var by = volume - Loudest(zone); foreach (var room in RoomsOf(zone)) room.Level += by; }
                zone.Muted = ClientRow.Flag(body, "muted") ?? zone.Muted;
                zone.AutoFill = ClientRow.Flag(ClientRow.Property(body, "autoFill"), "enabled") ?? zone.AutoFill;
                return View(zone);
            case ("PUT", ["clients"]): Group(zone, body.GetProperty("clients").Deserialize<string[]>()!); return Queue(zone);
            case ("PUT", ["sleep-timer"]): zone.SleepEnds = DateTimeOffset.Now.AddMinutes(body.GetProperty("minutes").GetInt32()); return Sleep(zone);
            case ("DELETE", ["sleep-timer"]): zone.SleepEnds = null; return Sleep(zone);
            case ("POST", ["play"]):
                if ((long?)ClientRow.Number(body, "item") is { } item) Start(zone, item, 0);
                else if (zone.Items.Count > 0) Start(zone, zone.Index >= 0 ? zone.Current!.Value : zone.Items[0].Id, zone.Index >= 0 ? zone.PositionMs : 0, zone.Transport == QueueTransport.Paused);
                break;
            case ("POST", ["pause"]): Halt(zone, QueueTransport.Paused, zone.PositionMs); break;
            case ("POST", ["stop"]): Halt(zone, QueueTransport.Stopped, 0); break;
            case ("POST", ["next"]): Next(zone, skipped: true); break;
            case ("POST", ["previous"]): if (zone.Items.Count > 0) Start(zone, zone.Items[Math.Max(0, zone.Index - 1)].Id, 0); break;
            case ("POST", ["seek"]):
                if (zone.Index >= 0) zone.PositionMs = Math.Clamp(body.GetProperty("positionMs").GetDouble(), 0, zone.LengthMs ?? 0);
                break;
            case ("PATCH", ["queue"]):
                if (ClientRow.Property(body, "repeat") is { } repeat) zone.Repeat = repeat.Deserialize<RepeatMode>(Json);
                zone.Shuffle = ClientRow.Flag(body, "shuffle") ?? zone.Shuffle;
                break;
            case ("POST", ["queue", "items"]): AddTo(zone, body.Deserialize<AddItems>(Json)!); break;
            case ("PATCH", ["queue", "items", var id]):
                var from = zone.Items.FindIndex(i => $"{i.Id}" == id); if (from < 0) throw Missing();
                var moved = zone.Items[from]; zone.Items.RemoveAt(from);
                zone.Items.Insert(Math.Clamp(body.GetProperty("index").GetInt32(), 0, zone.Items.Count), moved);
                break;
            case ("DELETE", ["queue", "items", var id]): Remove(zone, i => $"{i.Id}" == id); break;
            case ("POST", ["queue", "clear"]):
                if (ClientRow.Property(body, "items") is { } picked) { var ids = picked.Deserialize<long[]>()!; Remove(zone, i => ids.Contains(i.Id)); }
                else Remove(zone, i => ClientRow.Flag(body, "keepCurrent") != true || i.Id != zone.Current);
                break;
            case ("POST", ["queue", "save"]):
                var name = body.GetProperty("name").GetString()!;
                var same = _playlists.Find(p => p.Playlist.Name == name);
                if (same is not null && ClientRow.Flag(body, "overwrite") != true) throw new ApiException(HttpStatusCode.Conflict, "alreadyExists", "The server could not complete the request.");
                var saved = same ?? NewPlaylist(name);
                saved.Entries = [.. zone.Items.Select(i => new PlaylistEntry(++_id, i.Item))];
                return new QueueSaved(saved.Playlist with { Count = saved.Entries.Count }, 0);
            default: throw NotAvailable();
        }
        return Queue(zone);
    }
    // The zone plays in these rooms: one taken out gets a zone of its own, a zone left without rooms goes.
    private void Group(Zone zone, string[] clients)
    {
        foreach (var room in _rooms)
            if (clients.Contains(room.Client)) room.Zone = zone.Id;
            else if (room.Zone == zone.Id) { var own = new Zone($"zone-{++_id}"); _zones.Add(own); room.Zone = own.Id; }
        _zones.RemoveAll(z => z != zone && !RoomsOf(z).Any());
    }

    private void Add(Zone zone, IEnumerable<MediaItem> items, int index) => zone.Items.InsertRange(index, items.Select(i => new QueueItem(++_id, i)).ToArray());
    private void AddTo(Zone zone, AddItems add)
    {
        IEnumerable<MediaItem> items = add switch
        {
            { Tracks: { } tracks } => tracks, { Station: { } station } => [station],
            { Playlist: { } list } => PlaylistOf($"{list}").Entries.Select(e => e.Item).ToArray(),
            { Favorite: { } id } => (_favorites.Find(f => f.Id == id) ?? throw Missing()).Item is var kept && kept is Album album ? TracksOf(album.ProviderItemId) : [kept],
            { Node: { } node } => TracksOf(node.Id), _ => [],
        };
        if (add.Replace) { Halt(zone, QueueTransport.Stopped, 0); zone.Items.Clear(); zone.Current = null; }
        Add(zone, items, add.Next ? zone.Index + 1 : Math.Clamp(add.Index ?? zone.Items.Count, 0, zone.Items.Count));
    }
    private void Remove(Zone zone, Predicate<QueueItem> which)
    {
        var at = zone.Index;
        var next = at < 0 ? null : zone.Items.Skip(at).FirstOrDefault(i => !which(i));
        var playing = zone.Transport == QueueTransport.Playing;
        zone.Items.RemoveAll(which);
        if (at < 0 || next?.Id == zone.Current) return;
        if (next is not null && playing) Start(zone, next.Id, 0);
        else { Halt(zone, QueueTransport.Stopped, 0); zone.Current = next?.Id; }
    }
    private void Start(Zone zone, long item, double positionMs, bool resumed = false)
    {
        if (zone.Items.Find(i => i.Id == item) is not { } started) throw Missing();
        zone.Current = item; zone.PositionMs = positionMs; zone.Transport = QueueTransport.Playing;
        if (!resumed) _played.Insert(0, new(++_id, zone.Id, started.Item, DateTimeOffset.Now));
    }
    private static void Halt(Zone zone, QueueTransport transport, double positionMs)
    {
        zone.Transport = transport; zone.PositionMs = positionMs;
    }
    private void Next(Zone zone, bool skipped)
    {
        if (zone.Items.Count == 0) return;
        var at = zone.Index;
        if (zone.Repeat == RepeatMode.One && !skipped) { Start(zone, zone.Current!.Value, 0); return; }
        var next = zone.Shuffle && zone.Items.Count > 1 ? (at + Random.Shared.Next(1, zone.Items.Count)) % zone.Items.Count : at + 1;
        if (next >= zone.Items.Count && zone.AutoFill && zone.Repeat == RepeatMode.Off) Add(zone, Shuffled(DemoMusic.Tracks).Take(3), zone.Items.Count);
        if (next >= zone.Items.Count && zone.Repeat == RepeatMode.All) next = 0;
        if (next < zone.Items.Count) Start(zone, zone.Items[next].Id, 0); else Halt(zone, QueueTransport.Stopped, 0);
    }
    private static Track[] Shuffled(IReadOnlyList<Track> tracks) { var copy = tracks.ToArray(); Random.Shared.Shuffle(copy); return copy; }

    // --- The library --------------------------------------------------------------------------------------------
    private static CatalogItems Items(IReadOnlyList<Track>? tracks = null, IReadOnlyList<Album>? albums = null, IReadOnlyList<Artist>? artists = null,
        IReadOnlyList<RadioStation>? stations = null, IReadOnlyList<BrowseNode>? playlists = null) => new(tracks ?? [], albums ?? [], artists ?? [], stations ?? [], playlists);
    private static BrowseNode Node(Album a) => new(a.ProviderId, a.ProviderItemId, a.Title, a.ArtworkId, BrowseKind.Album, a.Artist, Playable: true);
    private static BrowseNode Node(Artist a) => new(a.ProviderId, a.ProviderItemId, a.Name, a.ArtworkId, BrowseKind.Artist, Playable: true);
    private static BrowseNode Node(string genre) => new(DemoMusic.Library, "genre:" + genre, genre, DemoMusic.Albums.First(a => a.Genre == genre).Album.ArtworkId, BrowseKind.Genre, Playable: true);
    private static string[] Genres => [.. DemoMusic.Albums.Select(a => a.Genre).Distinct().Order()];
    private static ProviderView[] Providers()
    {
        BrowseNode List(string provider, string id, string title, BrowseKind kind = BrowseKind.Folder) => new(provider, id, title, Kind: kind);
        return
        [
            new(DemoMusic.Library, ProviderState.Ready, "", Loc.T("Demo.Library"), ["search", "browse"],
                [List(DemoMusic.Library, "albums", Loc.T("Demo.Albums")), List(DemoMusic.Library, "artists", Loc.T("Demo.Artists")),
                 List(DemoMusic.Library, "tracks", Loc.T("Demo.Tracks")), List(DemoMusic.Library, "genres", Loc.T("Demo.Genres"))]),
            new(DemoMusic.Radio, ProviderState.Ready, "", Loc.T("Page.My stations"), ["search", "browse", "liveStream"],
                [List(DemoMusic.Radio, "stations", Loc.T("Demo.AllStations"), BrowseKind.Stations)]),
        ];
    }
    // The music in an album, an artist, a genre or a whole list.
    private static IReadOnlyList<Track> TracksOf(string node) => [.. AlbumsOf(node).SelectMany(a => a.Tracks)];
    private static IEnumerable<DemoMusic.Record> AlbumsOf(string node) => node.Split(':', 2) switch
    {
        ["album", _] => DemoMusic.Albums.Where(a => a.Album.ProviderItemId == node),
        ["artist", _] => DemoMusic.Albums.Where(a => a.Album.Artist == DemoMusic.Artists.FirstOrDefault(x => x.ProviderItemId == node)?.Name),
        ["genre", var genre] => DemoMusic.Albums.Where(a => a.Genre == genre),
        _ => DemoMusic.Albums,
    };
    private static BrowsePage BrowseLibrary(Dictionary<string, string> query)
    {
        var id = query.GetValueOrDefault("node", "");
        switch (id.Split(':')[0])
        {
            case "albums": return Page(query, [.. DemoMusic.Albums.Select(a => Node(a.Album)).OrderBy(n => n.Title, StringComparer.CurrentCulture)], n => n.Title, (nodes, _) => null) with { Layout = BrowseLayout.Grid };
            case "artists": return Page(query, [.. DemoMusic.Artists.Select(Node)], n => n.Title, (nodes, _) => null);
            case "genres": return Page(query, [.. Genres.Select(Node)], n => n.Title, (nodes, _) => null);
            case "genre": return Page(query, [.. AlbumsOf(id).Select(a => Node(a.Album))], n => n.Title, (nodes, _) => null) with { Node = Node(id[6..]), Layout = BrowseLayout.Grid };
            case "tracks": return Page(query, [.. DemoMusic.Tracks.OrderBy(t => t.Title, StringComparer.CurrentCulture)], t => $"{t.Title} {t.Artist}", (_, tracks) => Items(tracks));
            case "album": return Page(query, TracksOf(id), t => t.Title, (_, tracks) => Items(tracks)) with { Node = Node((AlbumsOf(id).FirstOrDefault() ?? throw Missing()).Album), Filterable = false };
            case "artist":
                var artist = DemoMusic.Artists.FirstOrDefault(a => a.ProviderItemId == id) ?? throw Missing();
                var albums = AlbumsOf(id).Select(a => Node(a.Album)).ToArray();
                return new([], Items(), Node(artist), Sections:
                    [new(Loc.T("Demo.Albums"), albums, Items(), Total: albums.Length, Layout: BrowseLayout.Grid), new(Loc.T("Demo.Tracks"), [], Items(TracksOf(id)))]);
            default: return new(Providers()[0].Root!, Items());
        }
    }
    // One page of a list, filtered by what is typed; of: its items, or null when they are nodes.
    private static BrowsePage Page<T>(Dictionary<string, string> query, IReadOnlyList<T> all, Func<T, string> text, Func<IReadOnlyList<T>, IReadOnlyList<T>, CatalogItems?> of)
    {
        var filter = query.GetValueOrDefault("filter", "");
        var matching = all.Where(x => text(x).Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        var page = matching.Skip(int.Parse(query.GetValueOrDefault("offset", "0"))).Take(int.Parse(query.GetValueOrDefault("limit", "60"))).ToArray();
        return new(page as BrowseNode[] ?? [], of(page, page) ?? Items(), Total: matching.Length, Filterable: true);
    }
    private SearchResult Search(Dictionary<string, string> query)
    {
        var text = query.GetValueOrDefault("q", "");
        var types = query.TryGetValue("types", out var named) ? named.Split(',') : ["tracks", "albums", "artists", "stations", "playlists"];
        var first = query.GetValueOrDefault("offset", "0") == "0";
        bool From(string provider) => first && (!query.TryGetValue("providers", out var only) || only == provider);
        T[] Find<T>(string type, string provider, IEnumerable<T> all, Func<T, string> words) => types.Contains(type) && From(provider)
            ? [.. all.Where(x => words(x).Contains(text, StringComparison.CurrentCultureIgnoreCase))] : [];
        var items = Items(Find("tracks", DemoMusic.Library, DemoMusic.Tracks, t => $"{t.Title} {t.Artist} {t.Album}"),
            Find("albums", DemoMusic.Library, DemoMusic.Albums.Select(a => a.Album), a => $"{a.Title} {a.Artist}"),
            Find("artists", DemoMusic.Library, DemoMusic.Artists, a => a.Name),
            Find("stations", DemoMusic.Radio, _stations.Select(s => s.Station), s => $"{s.Name} {s.Genre}"));
        return new(text, items, [new(DemoMusic.Library, items.Tracks.Count, items.Albums.Count, items.Artists.Count, 0), new(DemoMusic.Radio, 0, 0, 0, items.Stations.Count)], []);
    }

    // --- What people keep ---------------------------------------------------------------------------------------
    private static MediaItem Marked(JsonElement body) =>
        ClientRow.Property(body, "track") is { } track ? track.Deserialize<Track>(Json)! : ClientRow.Property(body, "album") is { } album ? album.Deserialize<Album>(Json)!
        : ClientRow.Property(body, "station") is { } station ? station.Deserialize<RadioStation>(Json)! : throw NotAvailable();
    private ItemStatus Status(ItemRef item)
    {
        bool Is(MediaItem kept) => kept switch
        {
            Track t => item.Kind == LikeKind.Track && t.ProviderId == item.ProviderId && t.ProviderItemId == item.ProviderItemId,
            Album a => item.Kind == LikeKind.Album && a.ProviderId == item.ProviderId && a.ProviderItemId == item.ProviderItemId,
            RadioStation s => item.Kind == LikeKind.Station && s.ProviderId == item.ProviderId && s.ProviderItemId == item.ProviderItemId,
            _ => false,
        };
        var like = _likes.Find(l => Is(l.Item)); var favorite = _favorites.Find(f => Is(f.Item));
        return new(item.Kind, item.ProviderId, item.ProviderItemId, like is not null, favorite is not null, like?.Id, favorite?.Id);
    }
    private List PlaylistOf(string id) => _playlists.Find(p => $"{p.Playlist.Id}" == id) ?? throw Missing();
    private List NewPlaylist(string name)
    {
        var list = new List(new(++_id, name, _playlists.Count, DateTimeOffset.Now, 0));
        _playlists.Add(list);
        return list;
    }
    private static long? FolderOf(JsonElement body, string name) => ClientRow.Number(body, name) is > 0 and var folder ? (long)folder : null;
    private object? ChangePlaylists(string method, string[] parts, JsonElement body)
    {
        switch (method, parts)
        {
            case ("POST", ["playlists"]): return NewPlaylist(body.GetProperty("name").GetString()!).Playlist;
            case ("PATCH", ["playlists", var id]):
                var list = PlaylistOf(id);
                if (ClientRow.Number(body, "folder") is not null) list.Playlist = list.Playlist with { Folder = FolderOf(body, "folder") };
                list.Playlist = list.Playlist with { Name = ClientRow.Text(body, "name") ?? list.Playlist.Name };
                if (ClientRow.Number(body, "position") is { } position)
                {
                    _playlists.Remove(list); _playlists.Insert(Math.Clamp((int)position, 0, _playlists.Count), list);
                    for (var i = 0; i < _playlists.Count; i++) _playlists[i].Playlist = _playlists[i].Playlist with { Position = i };
                }
                return list.Playlist with { Count = list.Entries.Count };
            case ("DELETE", ["playlists", var id]): _playlists.Remove(PlaylistOf(id)); return null;
            case ("POST", ["playlists", var id, "entries"]):
                var add = body.Deserialize<AddItems>(Json)!;
                IEnumerable<MediaItem> items = add.Tracks ?? (IEnumerable<MediaItem>?)(add.Node is { } node ? TracksOf(node.Id) : add.Station is { } station ? new MediaItem[] { station } : null) ?? throw NotAvailable();
                PlaylistOf(id).Entries.AddRange(items.Select(i => new PlaylistEntry(++_id, i)).ToArray());
                return null;
            case ("PATCH", ["playlists", var id, "entries", var entry]):
                var entries = PlaylistOf(id).Entries; var moved = entries.Find(e => $"{e.Id}" == entry) ?? throw Missing();
                entries.Remove(moved); entries.Insert(Math.Clamp(body.GetProperty("index").GetInt32(), 0, entries.Count), moved);
                return null;
            case ("DELETE", ["playlists", var id, "entries", var entry]): PlaylistOf(id).Entries.RemoveAll(e => $"{e.Id}" == entry); return null;
            case (_, ["playlist-folders", ..]):
                if (ChangeFolders(_playlistFolders, method, parts, body, out var folder) is { } gone)
                    foreach (var inside in _playlists.Where(p => p.Playlist.Folder == gone.Id)) inside.Playlist = inside.Playlist with { Folder = gone.Parent };
                return folder;
            default: throw NotAvailable();
        }
    }
    // A folder added, renamed or deleted (answered; what was in it goes one up).
    private PlaylistFolder? ChangeFolders(List<PlaylistFolder> folders, string method, string[] parts, JsonElement body, out PlaylistFolder? folder)
    {
        folder = null;
        if (method == "POST") { folders.Add(folder = new(++_id, body.GetProperty("name").GetString()!, FolderOf(body, "parent"))); return null; }
        var at = folders.FindIndex(f => $"{f.Id}" == parts.ElementAtOrDefault(1)); if (at < 0) throw Missing();
        if (method == "PATCH") { folder = folders[at] = folders[at] with { Name = body.GetProperty("name").GetString()! }; return null; }
        var gone = folders[at]; folders.RemoveAt(at);
        for (var i = 0; i < folders.Count; i++) if (folders[i].Parent == gone.Id) folders[i] = folders[i] with { Parent = gone.Parent };
        return gone;
    }
    // The assistant: always the same answer, which says that it is an example. A chat is kept with the others.
    private object Command(JsonElement body)
    {
        var reply = Loc.T("Demo.Answer");
        if (ClientRow.Text(body, "conversationId") is { } id)
        {
            var text = ClientRow.Text(body, "text") ?? "";
            if (_chats.Find(c => c.Id == id) is not { } chat) _chats.Add(chat = new(id, text.Length > 40 ? text[..40] + "…" : text));
            chat.Turns.Add((text, reply)); chat.Updated = DateTimeOffset.Now;
        }
        return new { reply };
    }

    // --- Events -------------------------------------------------------------------------------------------------
    private HttpResponseMessage Events()
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0));
        lock (_lock) { _events?.Writer.Complete(); _events = pipe; }
        var content = new StreamContent(pipe.Reader.AsStream());
        content.Headers.ContentType = new("text/event-stream");
        return new(HttpStatusCode.OK) { Content = content };
    }
    // Under the lock. Never waits: the pipe takes any amount, and a few bytes a second come.
    private void Emit(string? type)
    {
        if (_events is not { } events) return;
        events.Writer.Write(Encoding.UTF8.GetBytes(type is null ? ":\n" : $"event: {type}\ndata: {{}}\n\n"));
        if (events.Writer.FlushAsync().GetAwaiter().GetResult().IsCompleted) { events.Writer.Complete(); _events = null; }
    }
    // Once a second: what ended goes on to the next, a sleep timer that is over pauses, and the stream stays alive.
    private void Tick()
    {
        lock (_lock)
        {
            string? changed = null;
            foreach (var zone in _zones)
            {
                if (zone.SleepEnds <= DateTimeOffset.Now) { zone.SleepEnds = null; if (zone.Transport == QueueTransport.Playing) Halt(zone, QueueTransport.Paused, zone.PositionMs); changed = "queue.changed"; }
                if (zone.Transport == QueueTransport.Playing && zone.PositionMs >= zone.LengthMs) { Next(zone, skipped: false); changed = "queue.changed"; }
            }
            Emit(changed);
        }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _clock.Dispose();
            lock (_lock) { _events?.Writer.Complete(); _events = null; }
        }
        base.Dispose(disposing);
    }
}
