using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Multiroom.Server.Abstractions;
using Multiroom.Server.Providers.Tidal;

namespace Multiroom.Server.Providers.Qobuz;

// Qobuz's media browser, in the shape of Tidal's (TidalProvider.Browse.cs):
// the service's own lists, each paged, nothing counted or sorted unless
// Qobuz does it.
//
// The root: New releases, Awarded albums, Most streamed, Qobuz playlists,
// My collection and Genres. Nodes:
// - "featured:<type>": Qobuz's featured albums of that type, paged.
// - "playlists": Qobuz's editors' playlists, paged.
// - "genres": Qobuz's genres; "genre:<id>": the genre's new releases, paged.
// - "collection": the account's own playlists and favourite albums, artists
//   and tracks, as sections; each "collection/<part>" is paged.
// - "artist:<id>": albums and similar artists, as sections; each
//   "artist:<id>/<part>" is paged. The albums are those the artist is a main
//   artist of (ArtistAlbumsAsync).
// - "album:<id>", "playlist:<id>": their tracks, with a header.
// Albums, playlists and the collection's tracks can be queued as a whole:
// ExpandAsync pages through them.
public sealed partial class QobuzProvider
{
    public const string FeaturedPrefix = "featured:";
    public const string PlaylistsNode = "playlists";
    public const string GenresNode = "genres";
    public const string GenrePrefix = "genre:";
    public const string CollectionNode = "collection";

    private enum Holds
    {
        Albums,
        Artists,
        Tracks,
        Playlists,
    }

    private static readonly string[] FeaturedTypes = ["new-releases", "press-awards", "most-streamed"];

    private static readonly (string Id, string Title)[] Roots =
    [
        (FeaturedPrefix + "new-releases", "New releases"),
        (FeaturedPrefix + "press-awards", "Awarded albums"),
        (FeaturedPrefix + "most-streamed", "Most streamed"),
        (PlaylistsNode, "Qobuz playlists"),
        (CollectionNode, "My collection"),
        (GenresNode, "Genres"),
    ];

    // The collection's parts: its node, title, path and query, and the list
    // the answer holds them in.
    private static readonly (string Part, string Title, string Path, (string, string)[] Query, Holds Holds)[] CollectionParts =
    [
        ("own", "Your playlists", "playlist/getUserPlaylists", [], Holds.Playlists),
        ("albums", "Albums", "favorite/getUserFavorites", [("type", "albums")], Holds.Albums),
        ("artists", "Artists", "favorite/getUserFavorites", [("type", "artists")], Holds.Artists),
        ("tracks", "Tracks", "favorite/getUserFavorites", [("type", "tracks")], Holds.Tracks),
    ];

    private static readonly (string Part, string Title, string Path, (string, string)[] Query, Holds Holds)[] ArtistParts =
    [
        ("albums", "Albums", "artist/get", [("extra", "albums")], Holds.Albums),
        ("similar", "Similar artists", "artist/getSimilarArtists", [], Holds.Artists),
    ];

    // How many tracks one expansion asks for at a time.
    private const int ExpandPage = 100;

    public async Task<Result<BrowsePage, ProviderError>> BrowseAsync(BrowseRequest request,
        CancellationToken cancellationToken)
    {
        var nodeId = request.NodeId;
        if (request.Filter is not null || request.Letter is not null)
            return Result.Fail(ProviderError.InvalidArgument, $"{nodeId ?? "the root"}: Qobuz lists take no filter or letter");
        if (request.Sort is not null)
            return Result.Fail(ProviderError.InvalidArgument, $"{nodeId ?? "the root"} takes no sort");

        if (nodeId is null)
        {
            return new BrowsePage([.. Roots.Skip(request.Offset).Take(request.Limit)
                .Select(r => Node(r.Id, r.Title, BrowseKind.Root))], CatalogItems.Empty, Total: Roots.Length);
        }
        if (Featured(nodeId) is { } type)
            return await ListAsync("album/getFeatured", [("type", type)], Holds.Albums, nodeId,
                Roots.First(r => r.Id == nodeId).Title, request, cancellationToken).ConfigureAwait(false);
        if (nodeId == PlaylistsNode)
            return await ListAsync("playlist/getFeatured", [("type", "editor-picks")], Holds.Playlists, nodeId,
                "Qobuz playlists", request, cancellationToken).ConfigureAwait(false);
        if (nodeId == GenresNode)
            return await GenresAsync(request, cancellationToken).ConfigureAwait(false);
        if (IdOf(nodeId, GenrePrefix) is { } genre)
            return await ListAsync("album/getFeatured", [("type", "new-releases"), ("genre_id", Invariant(genre))],
                Holds.Albums, nodeId, "New releases", request, cancellationToken).ConfigureAwait(false);
        if (nodeId == CollectionNode)
            return await CollectionAsync(request.Limit, cancellationToken).ConfigureAwait(false);
        if (Collection(nodeId) is { } part)
            return await ListAsync(part.Path, part.Query, part.Holds, nodeId, part.Title, request, cancellationToken,
                playable: part.Holds == Holds.Tracks).ConfigureAwait(false);
        if (ArtistPart(nodeId) is { } artistPart)
        {
            var p = ArtistParts.First(a => a.Part == artistPart.Part);
            if (p.Part == "albums")
            {
                var albums = await ArtistAlbumsAsync(artistPart.Artist, request.Offset, request.Limit, nodeId, cancellationToken)
                    .ConfigureAwait(false);
                if (!albums.IsSuccess)
                    return albums.Failure;
                var section = Section(p.Title, albums.Value, p.Holds, null);
                return new BrowsePage(section.Nodes, section.Items, Node(nodeId, p.Title, BrowseKind.Section), section.Total,
                    Layout: section.Layout);
            }
            return await ListAsync(p.Path, [("artist_id", Invariant(artistPart.Artist)), .. p.Query], p.Holds, nodeId,
                p.Title, request, cancellationToken).ConfigureAwait(false);
        }
        if (IdOf(nodeId, ArtistPrefix) is { } artist)
            return await ArtistAsync(nodeId, artist, request, cancellationToken).ConfigureAwait(false);
        if (AlbumOf(nodeId) is { } album)
        {
            var answer = await Get("album/get", [("album_id", album)], request.Offset, request.Limit, nodeId,
                cancellationToken).ConfigureAwait(false);
            return answer.IsSuccess
                ? TracksPage(answer.Value, AlbumNode(answer.Value), answer.Value)
                : answer.Failure;
        }
        if (IdOf(nodeId, PlaylistPrefix) is { } playlist)
        {
            var answer = await Get("playlist/get", [("playlist_id", Invariant(playlist)), ("extra", "tracks")],
                request.Offset, request.Limit, nodeId, cancellationToken).ConfigureAwait(false);
            return answer.IsSuccess ? TracksPage(answer.Value, PlaylistNode(answer.Value), null) : answer.Failure;
        }
        return Result.Fail(ProviderError.NotFound, $"no node {nodeId}");
    }

    public async Task<Result<ExpandedContainer, ProviderError>> ExpandAsync(string nodeId, int limit,
        CancellationToken cancellationToken)
    {
        string? path = null;
        (string, string)[] query = [];
        if (AlbumOf(nodeId) is { } album)
            (path, query) = ("album/get", [("album_id", album)]);
        else if (IdOf(nodeId, PlaylistPrefix) is { } playlist)
            (path, query) = ("playlist/get", [("playlist_id", Invariant(playlist)), ("extra", "tracks")]);
        else if (Collection(nodeId) is { Holds: Holds.Tracks } tracksPart)
            (path, query) = (tracksPart.Path, tracksPart.Query);

        if (path is null)
        {
            return Roots.Any(r => r.Id == nodeId) || nodeId == GenresNode || IdOf(nodeId, GenrePrefix) is not null ||
                Collection(nodeId) is not null || ArtistPart(nodeId) is not null || IdOf(nodeId, ArtistPrefix) is not null
                ? Result.Fail(ProviderError.InvalidArgument, $"{nodeId} is opened, not queued")
                : Result.Fail(ProviderError.NotFound, $"no node {nodeId}");
        }

        var expanded = await ExpandPagesAsync(path, query, nodeId, limit, cancellationToken).ConfigureAwait(false);
        // An album queued whole is an audiobook when its track titles are
        // chapters (phase 31), as Tidal's.
        if (!expanded.IsSuccess || AlbumOf(nodeId) is null || expanded.Value.Tracks.Count == 0)
            return expanded;
        var (tracks, refused, truncated, _) = expanded.Value;
        if (!MediaTypeClassifier.LooksSpoken([.. tracks.Concat(refused.Select(r => r.Track)).Select(t => t.Title)]))
            return expanded;
        var spoken = MediaTypeClassifier.Classify(new MediaTypeEvidence(Provider: MediaType.Audiobook));
        Track Spoken(Track t) => t with { MediaType = spoken.Type, MediaTypeSource = spoken.Source };
        return new ExpandedContainer([.. tracks.Select(Spoken)], [.. refused.Select(r => r with { Track = Spoken(r.Track) })],
            truncated);
    }

    private async Task<Result<ExpandedContainer, ProviderError>> ExpandPagesAsync(string path, (string, string)[] query,
        string nodeId, int limit, CancellationToken cancellationToken)
    {
        var tracks = new List<Track>();
        var refused = new List<RefusedTrack>();
        var offset = 0;
        while (true)
        {
            var page = await Get(path, query, offset, ExpandPage, nodeId, cancellationToken).ConfigureAwait(false);
            if (!page.IsSuccess)
                return page.Failure;
            // An album's own answer is the album its tracks are on.
            var album = path == "album/get" ? page.Value : (JsonElement?)null;
            var list = page.Value.Get("tracks");
            var items = Items(list).ToList();
            foreach (var item in items)
            {
                if (ToTrack(item, album) is not { } track)
                    continue;
                if (tracks.Count == limit)
                    return new ExpandedContainer(tracks, refused, Truncated: true);
                if (item.Get("streamable") is { ValueKind: JsonValueKind.False })
                    refused.Add(new RefusedTrack(track, "Qobuz does not stream it"));
                else
                    tracks.Add(track);
            }
            offset += items.Count;
            if (items.Count < ExpandPage || (Total(list) is { } total && offset >= total))
                return new ExpandedContainer(tracks, refused, Truncated: false);
        }
    }

    // One paged list of what `holds` names, under its node.
    private async Task<Result<BrowsePage, ProviderError>> ListAsync(string path, (string, string)[] query, Holds holds,
        string nodeId, string title, BrowseRequest request, CancellationToken cancellationToken, bool playable = false)
    {
        var answer = await Get(path, query, request.Offset, request.Limit, nodeId, cancellationToken).ConfigureAwait(false);
        if (!answer.IsSuccess)
            return answer.Failure;
        var section = Section(title, answer.Value, holds, null);
        return new BrowsePage(section.Nodes, section.Items, Node(nodeId, title, BrowseKind.Section, playable),
            section.Total, Layout: section.Layout);
    }

    private async Task<Result<BrowsePage, ProviderError>> GenresAsync(BrowseRequest request, CancellationToken cancellationToken)
    {
        var answer = await Get("genre/list", [], request.Offset, request.Limit, GenresNode, cancellationToken)
            .ConfigureAwait(false);
        if (!answer.IsSuccess)
            return answer.Failure;
        var list = answer.Value.Get("genres");
        var genres = Items(list).Select(g => g.Number("id") is { } id && g.Text("name") is { } name
            ? new BrowseNode(ProviderId, GenrePrefix + Invariant(id), name, Kind: BrowseKind.Genre,
                Unplayable: "a genre is opened, not queued")
            : null).OfType<BrowseNode>().ToList();
        return new BrowsePage(genres, CatalogItems.Empty, Node(GenresNode, "Genres", BrowseKind.Root), Total(list));
    }

    // First pages of each part of the collection.
    private async Task<Result<BrowsePage, ProviderError>> CollectionAsync(int limit, CancellationToken cancellationToken)
    {
        var asked = CollectionParts.Select(p => Get(p.Path, p.Query, 0, limit, p.Title, cancellationToken)).ToList();
        var answers = await Task.WhenAll(asked).ConfigureAwait(false);
        // Not FirstOrDefault: a default Result reads as a failure.
        if (Array.FindIndex(answers, a => !a.IsSuccess) is var failed and >= 0)
            return answers[failed].Failure;
        var sections = CollectionParts.Select((part, i) => Section(part.Title, answers[i].Value, part.Holds,
            Node($"{CollectionNode}/{part.Part}", part.Title, BrowseKind.Section, playable: part.Holds == Holds.Tracks))).ToList();
        return new BrowsePage([], CatalogItems.Empty, Node(CollectionNode, "My collection", BrowseKind.Root),
            Sections: sections);
    }

    private async Task<Result<BrowsePage, ProviderError>> ArtistAsync(string nodeId, long artist, BrowseRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Offset != 0)
            return Result.Fail(ProviderError.InvalidArgument, $"{nodeId} is a page of sections; each pages on its own");
        var asked = ArtistParts.Select(p => p.Part == "albums"
            ? ArtistAlbumsAsync(artist, 0, request.Limit, $"{nodeId} {p.Title}", cancellationToken)
            : Get(p.Path, [("artist_id", Invariant(artist)), .. p.Query], 0, request.Limit,
                $"{nodeId} {p.Title}", cancellationToken)).ToList();
        var answers = await Task.WhenAll(asked).ConfigureAwait(false);
        // The artist's own answer (its albums) must come; similar artists
        // Qobuz does not have (404) are left out.
        if (!answers[0].IsSuccess)
            return answers[0].Failure;
        if (Array.FindIndex(answers, a => !a.IsSuccess && a.Failure.Code != ProviderError.NotFound) is var failed and >= 0)
            return answers[failed].Failure;
        var sections = new List<BrowseSection>();
        for (var i = 0; i < ArtistParts.Length; i++)
        {
            if (!answers[i].IsSuccess)
                continue;
            var part = ArtistParts[i];
            sections.Add(Section(part.Title, answers[i].Value, part.Holds,
                Node($"{nodeId}/{part.Part}", part.Title, BrowseKind.Section)));
        }
        var header = ToArtist(answers[0].Value) is { } found
            ? new BrowseNode(ProviderId, nodeId, found.Name, found.Artwork, BrowseKind.Artist,
                Unplayable: "an artist is opened, not queued")
            : Node(nodeId, "Artist", BrowseKind.Artist);
        return new BrowsePage([], CatalogItems.Empty, header, Sections: sections);
    }

    // The artist's answer with only the albums it is a main artist of (with
    // co-main artists too): Qobuz lists its featured, remixer and uncredited
    // ones among them. The whole list is read, 500 at a time and at most
    // MaxArtistAlbums, so that the page and the total count only those.
    private const int MaxArtistAlbums = 2000;

    private async Task<Result<JsonElement, ProviderError>> ArtistAlbumsAsync(long artist, int offset, int limit, string what,
        CancellationToken cancellationToken)
    {
        JsonElement? first = null;
        var kept = new List<JsonElement>();
        var read = 0;
        while (read < MaxArtistAlbums)
        {
            var answer = await _session.GetAsync("artist/get", [("artist_id", Invariant(artist)), ("extra", "albums"),
                ("offset", Invariant(read)), ("limit", "500")], what, cancellationToken).ConfigureAwait(false);
            if (!answer.IsSuccess)
                return answer.Failure;
            first ??= answer.Value;
            var list = answer.Value.Get("albums");
            var items = Items(list).ToList();
            kept.AddRange(items.Where(a => IsMainArtist(a, artist)));
            read += items.Count;
            if (items.Count == 0 || read >= (Total(list) ?? 0))
                break;
        }
        var page = JsonNode.Parse(first!.Value.GetRawText())!.AsObject();
        page["albums"] = new JsonObject
        {
            ["offset"] = offset,
            ["limit"] = limit,
            ["total"] = kept.Count,
            ["items"] = new JsonArray([.. kept.Skip(Math.Max(0, offset)).Take(Math.Clamp(limit, 1, 100)).Select(a => JsonNode.Parse(a.GetRawText()))]),
        };
        return JsonSerializer.SerializeToElement(page);
    }

    // An album without the credits list is kept: nothing says it is not the artist's.
    private static bool IsMainArtist(JsonElement album, long artist)
    {
        if (album.Get("artists") is not { ValueKind: JsonValueKind.Array } artists)
            return true;
        return artists.EnumerateArray().Any(a => a.Number("id") == artist && a.Get("roles") is { ValueKind: JsonValueKind.Array } roles
            && roles.EnumerateArray().Any(r => r.ValueKind == JsonValueKind.String && r.GetString() == "main-artist"));
    }

    // An album's or a playlist's tracks, under its own node as the header.
    private BrowsePage TracksPage(JsonElement container, BrowseNode? header, JsonElement? album)
    {
        var list = container.Get("tracks");
        return new BrowsePage([], CatalogItems.Empty with
        {
            Tracks = [.. Items(list).Select(t => ToTrack(t, album)).OfType<Track>()],
        }, header, Total(list));
    }

    // A section of what the answer holds: containers as nodes, tracks as items.
    // Every Qobuz list answer holds its list under the kind's name.
    private BrowseSection Section(string title, JsonElement answer, Holds holds, BrowseNode? more)
    {
        var list = answer.Get(holds switch
        {
            Holds.Albums => "albums",
            Holds.Artists => "artists",
            Holds.Tracks => "tracks",
            _ => "playlists",
        });
        var items = Items(list).ToList();
        if (holds == Holds.Tracks)
        {
            return new BrowseSection(title, [], CatalogItems.Empty with { Tracks = [.. items.Select(t => ToTrack(t)).OfType<Track>()] },
                more, Total(list));
        }
        var nodes = items.Select(holds switch
        {
            Holds.Albums => AlbumNode,
            Holds.Artists => (Func<JsonElement, BrowseNode?>)ArtistNode,
            _ => PlaylistNode,
        }).OfType<BrowseNode>().ToList();
        return new BrowseSection(title, nodes, CatalogItems.Empty, more, Total(list),
            holds == Holds.Artists ? BrowseLayout.List : BrowseLayout.Grid);
    }

    private BrowseNode? AlbumNode(JsonElement json) => ToAlbum(json) is { } album
        ? new BrowseNode(ProviderId, album.ProviderItemId, album.Title, album.Artwork, BrowseKind.Album,
            Join(album.Artist, album.Year?.ToString(CultureInfo.InvariantCulture),
                json.Number("tracks_count") is { } n ? Count(n, "track") : null),
            Playable: true)
        : null;

    private BrowseNode? ArtistNode(JsonElement json) => ToArtist(json) is { } artist
        ? new BrowseNode(ProviderId, artist.ProviderItemId, artist.Name, artist.Artwork, BrowseKind.Artist,
            Unplayable: "an artist is opened, not queued")
        : null;

    private BrowseNode? PlaylistNode(JsonElement json) =>
        json.Number("id") is { } id && json.Text("name") is { } name
            ? new BrowseNode(ProviderId, PlaylistPrefix + Invariant(id), name, PlaylistImage(json), BrowseKind.Playlist,
                Join(json.Get("owner")?.Text("name"), json.Number("tracks_count") is { } n ? Count(n, "track") : null),
                Playable: true)
            : null;

    private ArtworkRef? PlaylistImage(JsonElement json)
    {
        foreach (var name in (string[])["images300", "images150", "images"])
        {
            if (json.Get(name) is { ValueKind: JsonValueKind.Array } images &&
                images.EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.String } first &&
                ArtworkOf(first.GetString()) is { } artwork)
                return artwork;
        }
        return ArtworkOf(json.Text("image_rectangle"));
    }

    private static BrowseNode Node(string id, string title, BrowseKind kind, bool playable = false) =>
        new(ProviderId, id, title, Kind: kind, Playable: playable,
            Unplayable: playable ? null : "a list is opened, not queued");

    private static int? Total(JsonElement? list) => list?.Number("total") is { } total ? (int)total : null;

    private static string? Featured(string nodeId) =>
        nodeId.StartsWith(FeaturedPrefix, StringComparison.Ordinal) &&
        FeaturedTypes.Contains(nodeId[FeaturedPrefix.Length..], StringComparer.Ordinal)
            ? nodeId[FeaturedPrefix.Length..]
            : null;

    private static (string Part, string Title, string Path, (string, string)[] Query, Holds Holds)? Collection(string nodeId) =>
        nodeId.StartsWith(CollectionNode + "/", StringComparison.Ordinal) &&
        CollectionParts.FirstOrDefault(p => p.Part == nodeId[(CollectionNode.Length + 1)..]) is { Part: not null } part
            ? part
            : null;

    private static (long Artist, string Part)? ArtistPart(string nodeId)
    {
        var slash = nodeId.IndexOf('/', StringComparison.Ordinal);
        if (slash < 0 || IdOf(nodeId[..slash], ArtistPrefix) is not { } artist)
            return null;
        var part = nodeId[(slash + 1)..];
        return ArtistParts.Any(p => p.Part == part) ? (artist, part) : null;
    }

    private static string? AlbumOf(string nodeId) =>
        nodeId.StartsWith(AlbumPrefix, StringComparison.Ordinal) && IsAlbumId(nodeId[AlbumPrefix.Length..])
            ? nodeId[AlbumPrefix.Length..]
            : null;

    private static string Count(long count, string what) =>
        $"{count.ToString(CultureInfo.InvariantCulture)} {what}{(count == 1 ? "" : "s")}";

    private static string? Join(params string?[] parts)
    {
        var shown = parts.Where(p => !string.IsNullOrEmpty(p)).ToList();
        return shown.Count == 0 ? null : string.Join(" · ", shown);
    }
}
