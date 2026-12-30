using System.Text.Json;

namespace Multiroom.App.Api;

public sealed partial class MultiroomClient
{
    private async Task<T> SendTypedAsync<T>(HttpMethod method, string path, object body, CancellationToken ct) where T : class
    {
        var result = await SendAsync(method, path, body, ct).ConfigureAwait(false);
        try { return result?.Deserialize<T>(Json) ?? throw new JsonException(); }
        catch (JsonException) { throw new ApiException(System.Net.HttpStatusCode.OK, "invalidResponse", "The server returned an unexpected response."); }
    }
    public Task<IReadOnlyList<Playlist>> PlaylistsAsync(CancellationToken ct) => GetAsync<IReadOnlyList<Playlist>>("playlists", ct);
    public Task<Playlist> CreatePlaylistAsync(string name, CancellationToken ct) =>
        SendTypedAsync<Playlist>(HttpMethod.Post, "playlists", new { name }, ct);
    public Task<Playlist> PatchPlaylistAsync(long id, string? name, int? position, CancellationToken ct) =>
        SendTypedAsync<Playlist>(HttpMethod.Patch, $"playlists/{id}", new { name, position }, ct);
    public Task<JsonElement?> DeletePlaylistAsync(long id, CancellationToken ct) => SendAsync(HttpMethod.Delete, $"playlists/{id}", null, ct);
    // Into a folder; 0 moves it to the top.
    public Task<JsonElement?> MovePlaylistToFolderAsync(long id, long folder, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"playlists/{id}", new { folder }, ct);
    public Task<IReadOnlyList<PlaylistFolder>> PlaylistFoldersAsync(CancellationToken ct) => GetAsync<IReadOnlyList<PlaylistFolder>>("playlist-folders", ct);
    public Task<JsonElement?> CreatePlaylistFolderAsync(string name, long? parent, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "playlist-folders", new { name, parent }, ct);
    public Task<JsonElement?> RenamePlaylistFolderAsync(long id, string name, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"playlist-folders/{id}", new { name }, ct);
    public Task<JsonElement?> DeletePlaylistFolderAsync(long id, CancellationToken ct) => SendAsync(HttpMethod.Delete, $"playlist-folders/{id}", null, ct);
    public Task<IReadOnlyList<PlaylistEntry>> EntriesAsync(long id, CancellationToken ct) => GetAsync<IReadOnlyList<PlaylistEntry>>($"playlists/{id}/entries", ct);
    public Task<JsonElement?> AddEntriesAsync(long id, IReadOnlyList<Track> tracks, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"playlists/{id}/entries", new { tracks }, ct);
    // A node (an album) is expanded by its provider on the server.
    public Task<JsonElement?> AddEntriesAsync(long id, NodeReference node, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"playlists/{id}/entries", new { node }, ct);
    // A station is one entry; it plays until skipped.
    public Task<JsonElement?> AddEntriesAsync(long id, RadioStation station, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"playlists/{id}/entries", new { station }, ct);
    public Task<JsonElement?> MoveEntryAsync(long id, long entry, int index, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"playlists/{id}/entries/{entry}", new { index }, ct);
    public Task<JsonElement?> RemoveEntryAsync(long id, long entry, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, $"playlists/{id}/entries/{entry}", null, ct);
    // My stations: the household's own stations by stream URL (the webradio provider), in folders of their own. A
    // station's stream URL and logo URL never leave the server: a patch only replaces them.
    public Task<IReadOnlyList<StationEntry>> StationsAsync(CancellationToken ct) => GetAsync<IReadOnlyList<StationEntry>>("stations", ct);
    public Task<JsonElement?> AddStationAsync(StationFields station, long folder, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "stations", new { station.Name, station.StreamUrl, station.Homepage, station.Genre, station.Logo, folder }, ct);
    // An M3U or PLS file's text; the server answers the stations it added.
    public Task<IReadOnlyList<RadioStation>> ImportStationsAsync(string playlist, long folder, CancellationToken ct) =>
        SendTypedAsync<IReadOnlyList<RadioStation>>(HttpMethod.Post, "stations/import", new { playlist, folder }, ct);
    // Null keeps a field, an empty genre clears it.
    public Task<JsonElement?> PatchStationAsync(string station, StationFields fields, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"stations/{Escape(station)}", new { fields.Name, fields.StreamUrl, fields.Homepage, fields.Genre, fields.Logo }, ct);
    // Into a folder; 0 moves it to the top.
    public Task<JsonElement?> MoveStationToFolderAsync(string station, long folder, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"stations/{Escape(station)}", new { folder }, ct);
    public Task<JsonElement?> DeleteStationAsync(string station, CancellationToken ct) => SendAsync(HttpMethod.Delete, $"stations/{Escape(station)}", null, ct);
    public Task<IReadOnlyList<PlaylistFolder>> StationFoldersAsync(CancellationToken ct) => GetAsync<IReadOnlyList<PlaylistFolder>>("station-folders", ct);
    public Task<JsonElement?> CreateStationFolderAsync(string name, long? parent, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "station-folders", new { name, parent }, ct);
    public Task<JsonElement?> RenameStationFolderAsync(long id, string name, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"station-folders/{id}", new { name }, ct);
    public Task<JsonElement?> DeleteStationFolderAsync(long id, CancellationToken ct) => SendAsync(HttpMethod.Delete, $"station-folders/{id}", null, ct);
    public Task<IReadOnlyList<Favorite>> FavoritesAsync(CancellationToken ct) => GetAsync<IReadOnlyList<Favorite>>("favorites", ct);
    public Task<Favorite> AddFavoriteAsync(Track? track, RadioStation? station, CancellationToken ct) =>
        SendTypedAsync<Favorite>(HttpMethod.Post, "favorites", new { track, station }, ct);
    public Task<Favorite> AddFavoriteAsync(Album album, CancellationToken ct) =>
        SendTypedAsync<Favorite>(HttpMethod.Post, "favorites", new { album }, ct);
    public Task<JsonElement?> RemoveFavoriteAsync(long id, CancellationToken ct) => SendAsync(HttpMethod.Delete, $"favorites/{id}", null, ct);
    public Task<IReadOnlyList<LikedItem>> LikesAsync(CancellationToken ct) => GetAsync<IReadOnlyList<LikedItem>>("likes", ct);
    public Task<ProposalsView> ProposalsAsync(CancellationToken ct) => GetAsync<ProposalsView>("ai/proposals", ct);
    // Asks the AI for new proposals (202, the run); proposals.running and .changed bring the outcome.
    public Task<JsonElement?> RefreshProposalsAsync(CancellationToken ct) => SendAsync(HttpMethod.Post, "ai/proposals/refresh", null, ct);
    public Task<HistoryPage> HistoryAsync(int limit, CancellationToken ct) => GetAsync<HistoryPage>($"history?limit={limit}", ct);
    // Another system's last played tracks, albums, stations, playlists and nodes, newest first; the server puts them
    // below its own plays, each once.
    public Task<HistoryImported> ImportHistoryAsync(IReadOnlyList<MediaItem> played, CancellationToken ct) =>
        SendTypedAsync<HistoryImported>(HttpMethod.Post, "history", new
        {
            items = played.Select(i => new
            {
                track = i as Track, album = i as Album, station = i as RadioStation, node = i as MediaNode, playlist = (i as PlaylistRef)?.Id
            })
        }, ct);
    public Task<IReadOnlyList<ItemStatus>> ItemStatusesAsync(IReadOnlyList<ItemRef> items, CancellationToken ct) =>
        SendTypedAsync<IReadOnlyList<ItemStatus>>(HttpMethod.Post, "items/status", new { items }, ct);
    public Task<LikedItem> AddLikeAsync(Track track, CancellationToken ct) =>
        SendTypedAsync<LikedItem>(HttpMethod.Post, "likes", new { track }, ct);
    public Task<LikedItem> AddLikeAsync(Album album, CancellationToken ct) =>
        SendTypedAsync<LikedItem>(HttpMethod.Post, "likes", new { album }, ct);
    public Task<LikedItem> AddRadioLikeAsync(Track track, CancellationToken ct) =>
        SendTypedAsync<LikedItem>(HttpMethod.Post, "likes", new { metadata = new { track.Title, track.Artist, track.Album } }, ct);
    public Task<JsonElement?> RemoveLikeAsync(long id, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, $"likes/{id}", null, ct);
    public Task<RecommendationAnswer> RecommendAsync(Track? track, long? playlist, CancellationToken ct) =>
        SendTypedAsync<RecommendationAnswer>(HttpMethod.Post, "recommendations", new { track, playlist, limit = 20 }, ct);
    // A room's button or encoder: the gestures given, each {action, step, value, scope}; the others keep theirs.
    public Task<JsonElement?> PatchRoomInputAsync(string client, string input, object gestures, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"rooms/{Escape(client)}/inputs/{Escape(input)}", gestures, ct);
    public Task<JsonElement?> PatchRoomAsync(string client, RoomPatch patch, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"rooms/{Escape(client)}", patch, ct);
    // A room that is not connected, gone for good (server phase 39).
    public Task<JsonElement?> ForgetRoomAsync(string client, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, $"rooms/{Escape(client)}", null, ct);
    // UPnP speakers as rooms, their clients run by the server: a search (about 3 s), the rooms, adding and removing one.
    public Task<IReadOnlyList<UpnpSpeaker>> UpnpSpeakersAsync(CancellationToken ct) => GetAsync<IReadOnlyList<UpnpSpeaker>>("upnp/renderers", ct);
    public Task<UpnpRooms> UpnpRoomsAsync(CancellationToken ct) => GetAsync<UpnpRooms>("upnp/rooms", ct);
    public Task<JsonElement?> AddUpnpRoomAsync(string udn, string name, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "upnp/rooms", new { udn, name }, ct);
    public Task<JsonElement?> RemoveUpnpRoomAsync(string client, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, $"upnp/rooms/{Escape(client)}", null, ct);
    // A room's device settings through the core: key is network, leds, power, bluetooth or update (the client's
    // version and the newest package). Each answers JSON as the core or the update service gives it.
    public Task<JsonElement> RoomDeviceAsync(string client, string key, CancellationToken ct) =>
        GetAsync<JsonElement>($"rooms/{Escape(client)}/{Escape(key)}", ct);
    public Task<JsonElement?> PatchRoomDeviceAsync(string client, string key, object body, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"rooms/{Escape(client)}/{Escape(key)}", body, ct);
    // standbyOn, standbyOff, toggleStandby or deepSleep.
    public Task<JsonElement?> RoomPowerAsync(string client, string action, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"rooms/{Escape(client)}/power", new { action }, ct);
    public Task<JsonElement?> WakeRoomAsync(string client, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"rooms/{Escape(client)}/wake", null, ct);
    public Task<JsonElement?> RescanAudioAsync(string client, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"rooms/{Escape(client)}/rescan", null, ct);
    public Task<JsonElement?> RemoveRoomImageAsync(string client, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, $"rooms/{Escape(client)}/image", null, ct);
    public async Task SetRoomImageAsync(string client, byte[] image, string contentType, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Put, $"rooms/{Escape(client)}/image");
        request.Content = new ByteArrayContent(image);
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        using var response = await OpenAsync(request, ct).ConfigureAwait(false);
    }
    // One of the client's own settings commands (its web page's), relayed whole by the server and the core
    // (POST rooms/{client}/control): the client's answer, without its ok.
    public async Task<JsonElement> ClientControlAsync(string client, string command, object? parameters, CancellationToken ct)
    {
        var answer = await SendAsync(HttpMethod.Post, $"rooms/{Escape(client)}/control",
            parameters is null ? new { command } : new { command, @params = parameters }, ct).ConfigureAwait(false);
        return answer is { } a && a.TryGetProperty("answer", out var body) ? body.Clone() : default;
    }
    // The house's equalizer profiles (built in and own): name, builtIn, preampDb, bands.
    public Task<JsonElement> EqualizerProfilesAsync(CancellationToken ct) => GetAsync<JsonElement>("equalizer/profiles", ct);
    // A profile copied into the room and switched on.
    public Task<JsonElement?> SaveEqualizerProfileAsync(string name, double preampDb, object bands, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, $"equalizer/profiles/{Escape(name)}", new { preampDb, bands }, ct);
    // The household's listeners (GET users): their names.
    public async Task<IReadOnlyList<string>> UserNamesAsync(CancellationToken ct) =>
        (await GetAsync<JsonElement>("users", ct).ConfigureAwait(false)).EnumerateArray()
            .Select(u => u.TryGetProperty("name", out var name) ? name.GetString() : null).OfType<string>().ToArray();
    // Timed plays: a PUT replaces the whole definition; a delete stops what it started.
    public Task<IReadOnlyList<TimedPlay>> TimedPlaysAsync(CancellationToken ct) => GetAsync<IReadOnlyList<TimedPlay>>("timed-plays", ct);
    public Task<TimedPlay> AddTimedPlayAsync(TimedPlayDefinition definition, CancellationToken ct) =>
        SendTypedAsync<TimedPlay>(HttpMethod.Post, "timed-plays", definition, ct);
    public Task<TimedPlay> SaveTimedPlayAsync(long id, TimedPlayDefinition definition, CancellationToken ct) =>
        SendTypedAsync<TimedPlay>(HttpMethod.Put, $"timed-plays/{id}", definition, ct);
    public Task<JsonElement?> DeleteTimedPlayAsync(long id, CancellationToken ct) => SendAsync(HttpMethod.Delete, $"timed-plays/{id}", null, ct);
    // The listeners with when each was added (GET users), adding one, and removing one: their likes, favourites,
    // plays and book positions go to the household (keep) or are deleted with them.
    public Task<JsonElement> UsersAsync(CancellationToken ct) => GetAsync<JsonElement>("users", ct);
    public Task<JsonElement?> AddUserAsync(string name, CancellationToken ct) => SendAsync(HttpMethod.Post, "users", new { name }, ct);
    public Task<JsonElement?> RemoveUserAsync(string name, bool keep, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, $"users/{Escape(name)}?data={(keep ? "household" : "delete")}", null, ct);
    // Every client the core hears, and pointing one at this core or at none (always through the core).
    public Task<DiscoveredClients> DiscoveredClientsAsync(CancellationToken ct) => GetAsync<DiscoveredClients>("clients/discovered", ct);
    public Task<JsonElement?> AttachClientAsync(string client, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"clients/{Escape(client)}/attach", null, ct);
    public Task<JsonElement?> DetachClientAsync(string client, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"clients/{Escape(client)}/detach", null, ct);
}
