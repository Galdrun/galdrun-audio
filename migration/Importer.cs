using System.Net;
using System.Text;
using Multiroom.App.Api;

namespace Galdrun.Migration;

// Looks the exported items up in Galdrun and adds them there. Local songs are found by their file's path below the
// share, else by title, artist and length; TIDAL songs and TuneIn stations by their id.
public sealed class Importer(MultiroomClient galdrun, CancellationToken ct)
{
    // Two files of one song differ by little; another version of it by more.
    private const double SameSongSeconds = 5;

    private readonly Dictionary<Item, (MediaItem? Found, string? Note)> _resolved = [];
    private readonly Dictionary<string, IReadOnlyList<Track>?> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _shares = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, ProviderView> _providers = [];
    private Dictionary<string, long> _playlists = [];
    private HashSet<string> _favorites = [];

    // What Galdrun has now; first of all, and again before anything is added.
    public async Task RefreshAsync()
    {
        _providers = (await galdrun.ProvidersAsync(ct)).ToDictionary(p => p.Id);
        _playlists = (await galdrun.PlaylistsAsync(ct)).GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        _favorites = (await galdrun.FavoritesAsync(ct)).Select(f => Key(f.Item)).ToHashSet();
    }

    public bool HasPlaylist(string name) => _playlists.ContainsKey(name.Trim());

    public bool HasFavorite(MediaItem item) => _favorites.Contains(Key(item));

    public async Task AddFavoriteAsync(MediaItem item)
    {
        if (item is Album album)
            await galdrun.AddFavoriteAsync(album, ct);
        else
            await galdrun.AddFavoriteAsync(item as Track, item as RadioStation, ct);
        _favorites.Add(Key(item));
    }

    // Whole or not at all: a half-filled one would be skipped by its name on the next run.
    public async Task AddPlaylistAsync(string name, IReadOnlyList<MediaItem> items)
    {
        var playlist = await galdrun.CreatePlaylistAsync(name, ct);
        try
        {
            for (var i = 0; i < items.Count;)
            {
                if (items[i] is RadioStation station)
                {
                    await galdrun.AddEntriesAsync(playlist.Id, station, ct);
                    i++;
                    continue;
                }
                var tracks = items.Skip(i).TakeWhile(x => x is Track).Cast<Track>().ToList();
                await galdrun.AddEntriesAsync(playlist.Id, tracks, ct);
                i += tracks.Count;
            }
        }
        catch
        {
            try { await galdrun.DeletePlaylistAsync(playlist.Id, default); }
            catch (Exception e) when (e is ApiException or HttpRequestException or OperationCanceledException) { } // the first failure is the one to tell
            throw;
        }
        _playlists[name.Trim()] = playlist.Id;
    }

    // Newest first: how many Galdrun could take, and how many of those its history did not have yet. A playlist is found
    // by its name only now, as it may have been copied just before.
    public async Task<(int Taken, int Added)> AddPlaysAsync(IReadOnlyList<MediaItem> played)
    {
        List<MediaItem> taken = [.. played.Select(i => i is not PlaylistRef list ? i
            : _playlists.TryGetValue(list.Name.Trim(), out var id) ? list with { Id = id } : null).OfType<MediaItem>()];
        if (taken.Count == 0)
            return (0, 0);
        try
        {
            return (taken.Count, (await galdrun.ImportHistoryAsync(taken, ct)).Added);
        }
        catch (ApiException e) when (e.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            throw new MigrationException("this Galdrun server is too old to take what was last played; update it first");
        }
    }

    // A last played item in Galdrun. `copied`: the names of the playlists that can be copied along with it.
    public async Task<(MediaItem? Found, string? Note)> FindPlayAsync(Item item, IReadOnlySet<string> copied)
    {
        if (item is { Kind: ItemKind.Playlist, Source: "Playlists" })
            return HasPlaylist(item.Title) || copied.Contains(item.Title) ? (new PlaylistRef(0, item.Title.Trim()), null) : (null, "not found in Galdrun");
        if (item is { Kind: ItemKind.Folder, Share: { } share })
        {
            foreach (var root in await RootsAsync(share))
            {
                var separator = root.Contains('\\') ? '\\' : '/';
                var folder = item.Path is null ? root : root + separator + item.Path.Replace('/', separator);
                if (await TracksAsync("local", folder) is not null)
                    return (new MediaNode("local", folder, item.Title), null);
            }
            return (null, "not found in Galdrun");
        }
        // By its id first: a search does not list every album.
        if (item is { Kind: ItemKind.Album, Source: "Tidal" } && IsNumber(item.Id) && _providers.GetValueOrDefault("tidal")?.State == ProviderState.Ready &&
            await TracksAsync("tidal", $"album:{item.Id}") is { Count: > 0 })
            return (new Album("tidal", $"album:{item.Id}", item.Title, item.Artist), null);
        return await FindAsync(item);
    }

    // The item in Galdrun, or null; Note says why not, or what is special about it.
    public async Task<(MediaItem? Found, string? Note)> FindAsync(Item item) =>
        _resolved.TryGetValue(item, out var known) ? known : _resolved[item] = await LookUpAsync(item);

    private async Task<(MediaItem? Found, string? Note)> LookUpAsync(Item item)
    {
        var provider = item.Source switch { "My Music" => "local", "Tidal" => "tidal", "RadioTime" => "tunein", _ => null };
        if (provider is null)
            return (null, $"Galdrun has no source for {item.Source}");
        if (!_providers.TryGetValue(provider, out var view) || view.State != ProviderState.Ready)
            return (null, $"{view?.DisplayName ?? provider} is not set up in Galdrun");
        TimeSpan? duration = item.Seconds is { } s ? TimeSpan.FromSeconds(s) : null;
        if (provider == "tidal" && item.Kind == ItemKind.Track && IsNumber(item.Id))
            return await TidalAsync(item, new Track(provider, $"track:{item.Id}", item.Title, item.Artist, item.Album, duration));
        MediaItem? found = (provider, item.Kind) switch
        {
            ("tunein", ItemKind.Station) when item.Id is ['s', .. var digits] && IsNumber(digits) =>
                new RadioStation(provider, $"station:{item.Id}", item.Title),
            ("local", ItemKind.Track) => await ByPathAsync(item) ?? await BySearchAsync(item),
            (_, ItemKind.Album) => await AlbumAsync(provider, item),
            _ => null,
        };
        return (found, found is null ? "not found in Galdrun" : null);
    }

    private async Task<(MediaItem? Found, string? Note)> TidalAsync(Item item, Track asked)
    {
        // TIDAL renumbers a song when its album is released again: one whose id it no longer lists becomes the same
        // song of the same album.
        // A search does not list every version of a song; its album does.
        bool Listed(IEnumerable<Track> tracks) => tracks.Any(t => t.ProviderItemId == asked.ProviderItemId);
        var listed = (await SearchAsync($"{item.Title} {item.Artist}", "tracks", "tidal")).Tracks.ToList();
        if (Listed(listed))
            return (asked, null);
        foreach (var album in (await SearchAsync($"{item.Album} {item.Artist}", "albums", "tidal")).Albums
            .Where(a => Same(a.Title, item.Album)).Take(5))
        {
            listed.AddRange(await TracksAsync("tidal", album.ProviderItemId) ?? []);
            if (Listed(listed))
                return (asked, null);
        }
        var sameAlbum = listed.Where(t => Same(t.Artist, item.Artist) && Same(t.Album, item.Album)).ToList();
        // Renamed too, "Song (Edit)" to "Song": then only at the very same length.
        var now = Best(item, sameAlbum) ?? sameAlbum.FirstOrDefault(t => Same(Core(t.Title), Core(item.Title)) &&
            t.Duration is { } d && item.Seconds is { } s && Math.Abs(d.TotalSeconds - s) <= 1);
        return now is null
            ? (asked, "TIDAL does not list it any more; it may not play")
            : (now, "TIDAL has it under a new id, which is used");
    }

    private async Task<Track?> ByPathAsync(Item item)
    {
        if (item.Share is null || item.Path is null)
            return null;
        var slash = item.Path.LastIndexOf('/');
        foreach (var root in await RootsAsync(item.Share))
        {
            // A folder of a Windows server is '\' separated, one on a share or on Linux '/'.
            var separator = root.Contains('\\') ? '\\' : '/';
            var directory = slash < 0 ? root : root + separator + item.Path[..slash].Replace('/', separator);
            if (await TracksAsync("local", directory) is { } tracks && Best(item, tracks) is { } track)
                return track;
        }
        return null;
    }

    // The library folders that may be Raumfeld's share: one of its name, or one directly in a library folder.
    private async Task<List<string>> RootsAsync(string share)
    {
        if (_shares.TryGetValue(share, out var known))
            return known;
        var roots = new List<string>();
        foreach (var root in (await galdrun.BrowseAsync("local", "folders", 0, null, null, null, ct)).Nodes)
        {
            if (root.Title.TrimEnd('/', '\\').Split('/', '\\')[^1].Equals(share, StringComparison.OrdinalIgnoreCase))
                roots.Add(root.NodeId);
            roots.AddRange((await galdrun.BrowseAsync("local", root.NodeId, 0, null, null, null, ct)).Nodes
                .Where(n => n.Title.Equals(share, StringComparison.OrdinalIgnoreCase)).Select(n => n.NodeId));
        }
        return _shares[share] = roots;
    }

    // The tracks directly in a folder or an album; null when the provider has no such node.
    private async Task<IReadOnlyList<Track>?> TracksAsync(string provider, string node)
    {
        if (_nodes.TryGetValue(node, out var known))
            return known;
        var tracks = new List<Track>();
        try
        {
            while (true)
            {
                var page = (await galdrun.BrowseAsync(provider, node, tracks.Count, null, null, null, ct)).Items.Tracks;
                tracks.AddRange(page);
                if (page.Count == 0)
                    return _nodes[node] = tracks;
            }
        }
        catch (ApiException e) when (e.Status == HttpStatusCode.NotFound)
        {
            return _nodes[node] = null;
        }
    }

    private async Task<Track?> BySearchAsync(Item item) =>
        Best(item, (await SearchAsync($"{item.Title} {item.Artist}", "tracks", "local")).Tracks
            .Where(t => Same(t.Artist, item.Artist)));

    private async Task<Album?> AlbumAsync(string provider, Item item)
    {
        var albums = (await SearchAsync(item.Title, "albums", provider)).Albums
            .Where(a => Same(a.Title, item.Title)).ToList();
        return albums.FirstOrDefault(a => Same(a.Artist, item.Artist)) ?? (albums is [var only] ? only : null);
    }

    // A source that failed to answer is no "not found".
    private async Task<CatalogItems> SearchAsync(string query, string types, string provider)
    {
        var result = await galdrun.SearchAsync(query, 0, types, null, provider, ct);
        return result.Failures is [var failure, ..]
            ? throw new MigrationException($"searching {failure.Provider} failed: {failure.Message}")
            : result.Items;
    }

    // The same title and about the same length: of the same album first, then the closest length.
    private static Track? Best(Item item, IEnumerable<Track> tracks)
    {
        double Off(Track t) => t.Duration is { } d && item.Seconds is { } s ? Math.Abs(d.TotalSeconds - s) : 0;
        return tracks.Where(t => Same(t.Title, item.Title) && Off(t) <= SameSongSeconds)
            .OrderByDescending(t => Same(t.Album, item.Album)).ThenBy(Off).FirstOrDefault();
    }

    private static bool Same(string? a, string? b) => Fold(a) == Fold(b);

    // Lower case, no accents, letters and digits only.
    private static string Fold(string? text) => string.Concat((text ?? "").Replace("&", "and", StringComparison.Ordinal)
        .Normalize(NormalizationForm.FormD).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));

    // A title without what it says in brackets.
    private static string Core(string title) => title.IndexOfAny(['(', '['], 1) is > 0 and var at ? title[..at] : title;

    private static bool IsNumber(string? text) => text is { Length: > 0 } && text.All(char.IsAsciiDigit);

    public static string Key(MediaItem item) => item switch
    {
        Track t => $"track {t.ProviderId} {t.ProviderItemId}",
        Album a => $"album {a.ProviderId} {a.ProviderItemId}",
        RadioStation s => $"station {s.ProviderId} {s.ProviderItemId}",
        PlaylistRef p => $"playlist {p.Name}",
        MediaNode n => $"node {n.ProviderId} {n.ProviderItemId}",
        _ => $"other {item.ArtworkId}",
    };
}
