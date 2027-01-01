using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Multiroom.Server.Abstractions;
using Multiroom.Server.Providers.Streaming;
using Multiroom.Server.Providers.Tidal;

namespace Multiroom.Server.Providers.Qobuz;

public static class QobuzServiceCollectionExtensions
{
    // `directory` holds the token and the artwork cache: <dataDirectory>/qobuz.
    // Tracks are streamed through a StreamWindow under `streaming`. The
    // application is the one entered (ProviderCredentials), else the config's;
    // without either there is no provider.
    public static IServiceCollection AddQobuz(this IServiceCollection services, QobuzSettings settings,
        StreamingSettings streaming, string directory)
    {
        var inConfig = settings.AppId.Length > 0;
        return services.AddProvider(QobuzProvider.ProviderId, s =>
        {
            var app = settings;
            var set = s.GetRequiredService<ProviderCredentials>().Of(QobuzProvider.ProviderId);
            if (set.ContainsKey("appId"))
            {
                app = new QobuzSettings(set["appId"], set["appSecret"], settings.Quality, settings.ArtworkCacheBytes,
                    set.GetValueOrDefault("privateKey"));
            }
            else if (!inConfig)
            {
                return null;
            }
            var provider = new QobuzProvider(app, streaming, directory,
                s.GetRequiredService<ILoggerFactory>().CreateLogger<QobuzProvider>());
            provider.Start();
            return provider;
        }, linkedBefore: () => File.Exists(Path.Combine(directory, "token.json")),
            setup: new ProviderSetup("Qobuz", inConfig,
                [new("appId", Required: true), new("appSecret", Required: true), new("privateKey")]));
    }
}

// Qobuz, through the API its own apps use (www.qobuz.com/api.json/0.2):
// search, the media browser (featured albums and playlists, genres, the
// account's favourites, artist pages) and queueing a container whole, tracks
// streamed through the provider's StreamWindow, and cover art. The account
// is linked by signing in with its email and password (QobuzSession); until
// it is, the status is AuthRequired and every call is Unavailable.
//
// Ids: a track is "track:<id>", an album "album:<id>" (Qobuz's album ids are
// letters and digits), an artist "artist:<id>" and a playlist
// "playlist:<id>"; the browser's nodes are in QobuzProvider.Browse.cs.
// Artwork references are paths under Qobuz's image server.
public sealed partial class QobuzProvider : IProvider, ISearchProvider, IBrowseProvider, IStreamResolver,
    IArtworkProvider, IContainerExpander, ITrackDurationProvider, IDisposable
{
    public const string ProviderId = "qobuz";
    public const string TrackPrefix = "track:";
    public const string AlbumPrefix = "album:";
    public const string ArtistPrefix = "artist:";
    public const string PlaylistPrefix = "playlist:";

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    private readonly QobuzSettings _settings;
    private readonly QobuzEndpoints _endpoints;
    private readonly HttpClient _http;
    private readonly ILogger _log;
    private readonly StreamWindow _tracks;
    private readonly ArtworkCache _artwork;
    private readonly QobuzSession _session;
    private volatile string? _granted;
    private int _disposed;

    public QobuzProvider(QobuzSettings settings, StreamingSettings streaming, string directory, ILogger log,
        QobuzEndpoints? endpoints = null)
    {
        _settings = settings;
        _endpoints = endpoints ?? QobuzEndpoints.Default;
        _http = new HttpClient(new SocketsHttpHandler
        {
            // The audio goes on as it came: nothing on the media path is
            // compressed or decompressed.
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        })
        {
            Timeout = RequestTimeout,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(Branding.ServerName);
        _log = log;
        _session = new QobuzSession(_http, settings, _endpoints, Path.Combine(directory, "token.json"), log);
        _tracks = new StreamWindow(_http, streaming, Path.Combine(streaming.Directory, ProviderId), log);
        _artwork = new ArtworkCache(Path.Combine(directory, "artwork"), settings.ArtworkCacheBytes, _http);
    }

    public string Id => ProviderId;

    public string DisplayName => "Qobuz";

    public ProviderCapabilities Capabilities => ProviderCapabilities.Search | ProviderCapabilities.Browse |
        ProviderCapabilities.Stream | ProviderCapabilities.Artwork | ProviderCapabilities.Expand;

    // Reads the kept sign-in.
    public void Start() => _session.Start();

    // The redirect's parameter that carries the sign-in's code.
    public const string CodeParameter = QobuzSession.CodeParameter;

    // The code in what the owner pasted (the address or the code alone).
    public static string? CodeIn(string? text) => QobuzSession.CodeIn(text);

    // Starts a sign-in on Qobuz's page, which returns to `redirect`.
    public Result<QobuzLoginStart, ProviderError> StartLogin(Uri redirect) => _session.StartLogin(redirect);

    // Completes it with the code Qobuz returned; the answer is the status
    // after it. `state` as QobuzSession.CompleteLoginAsync takes it.
    public async Task<Result<ProviderStatus, ProviderError>> CompleteLoginAsync(string? state, string? code,
        CancellationToken cancellationToken)
    {
        var login = await _session.CompleteLoginAsync(state, code, cancellationToken).ConfigureAwait(false);
        return login.IsSuccess ? await GetStatusAsync(cancellationToken).ConfigureAwait(false) : login.Failure;
    }

    public Task<ProviderStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        var (images, imageBytes) = _artwork.Held;
        var caches = $"{_tracks.Describe()}; " +
            $"artwork {images} image(s), {imageBytes} of {_artwork.Capacity} bytes";
        var token = _session.Token;
        return Task.FromResult(token is null
            ? new ProviderStatus(ProviderState.AuthRequired, $"{_session.Waiting}; {caches}")
            : new ProviderStatus(ProviderState.Ready,
                $"user {token.UserId} ({token.CountryCode ?? "?"}, {token.Plan ?? "no streaming subscription"}), " +
                $"quality {_settings.Quality}" +
                (_granted is { } granted && granted != Invariant(FormatId(_settings.Quality)) ? $" (Qobuz grants format {granted})" : "") +
                $"; {caches}"));
    }

    public async Task<Result<CatalogItems, ProviderError>> SearchAsync(string text, SearchKinds kinds, int offset,
        int limit, CancellationToken cancellationToken)
    {
        const SearchKinds held = SearchKinds.Tracks | SearchKinds.Albums | SearchKinds.Artists | SearchKinds.Playlists;
        if (string.IsNullOrWhiteSpace(text) || (kinds & held) == 0)
            return CatalogItems.Empty;
        var found = await _session.GetAsync("catalog/search", [("query", text), .. Page(offset, limit)], "search",
            cancellationToken).ConfigureAwait(false);
        if (!found.IsSuccess)
            return found.Failure;
        var json = found.Value;
        IEnumerable<JsonElement> Of(SearchKinds kind, string name) => kinds.HasFlag(kind) ? Items(json.Get(name)) : [];
        return new CatalogItems(
            [.. Of(SearchKinds.Tracks, "tracks").Select(t => ToTrack(t)).OfType<Track>()],
            [.. Of(SearchKinds.Albums, "albums").Select(ToAlbum).OfType<Album>()],
            [.. Of(SearchKinds.Artists, "artists").Select(ToArtist).OfType<Artist>()],
            [],
            [.. Of(SearchKinds.Playlists, "playlists").Select(PlaylistNode).OfType<BrowseNode>()]);
    }

    public async Task<Result<TimeSpan?, ProviderError>> GetTrackDurationAsync(string itemId, CancellationToken cancellationToken)
    {
        if (IdOf(itemId, TrackPrefix) is not { } id)
            return Result.Fail(ProviderError.NotFound, $"no track {itemId}");
        var metadata = await _session.GetAsync("track/get", [("track_id", Invariant(id))], itemId, cancellationToken)
            .ConfigureAwait(false);
        if (!metadata.IsSuccess)
            return metadata.Failure;
        return metadata.Value.Number("id") == id && metadata.Value.Number("duration") is > 0 and { } seconds
            ? TimeSpan.FromSeconds(seconds) : (TimeSpan?)null;
    }

    // Through the stream window: a track another zone is playing in the
    // format asked for is shared without asking Qobuz; a replay asks again.
    public Task<Result<ResolvedStream, ProviderError>> ResolveAsync(Track track, CancellationToken cancellationToken)
    {
        if (IdOf(track.ProviderItemId, TrackPrefix) is not { } id)
            return Task.FromResult<Result<ResolvedStream, ProviderError>>(
                Result.Fail(ProviderError.NotFound, $"no track {track.ProviderItemId}"));
        var format = FormatId(_settings.Quality);
        return _tracks.GetAsync($"{id}-{format}", track.Title, ct => ManifestAsync(id, format, track.Title, ct),
            cancellationToken);
    }

    public Task<Result<Artwork, ProviderError>> GetArtworkAsync(ArtworkRef reference,
        CancellationToken cancellationToken)
    {
        var path = reference.Reference;
        if (reference.ProviderId != ProviderId || !IsImagePath(path))
            return Task.FromResult<Result<Artwork, ProviderError>>(Result.Fail(ProviderError.NotFound, $"no artwork {path}"));
        return _artwork.GetAsync(path, new Uri(_endpoints.Images, path), path, cancellationToken);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _tracks.Dispose();
        _http.Dispose();
    }

    // Called again by the stream window when the signed URL expires.
    private async Task<Result<StreamManifest, ProviderError>> ManifestAsync(long id, int format, string name,
        CancellationToken cancellationToken)
    {
        var answer = await _session.FileUrlAsync(id, format, name, cancellationToken).ConfigureAwait(false);
        if (!answer.IsSuccess)
            return answer.Failure;
        var json = answer.Value;
        // A preview (30 s) is all Qobuz gives an account without the rights
        // to the track: it is refused, not played as the track.
        if (json.Get("sample") is { ValueKind: JsonValueKind.True })
            return Result.Fail(ProviderError.Unavailable, $"{name}: Qobuz offers only a preview of it to this account");
        if (!Uri.TryCreate(json.Text("url"), UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            return Result.Fail(ProviderError.Failed, $"{name}: Qobuz's answer names no stream");

        // Qobuz answers with the format it grants, which the account or the
        // track may hold below the one asked for.
        var granted = json.Number("format_id");
        var grant = granted is { } g ? Invariant(g) : "unknown";
        if (granted is not null && granted != format && _granted != grant)
            LogDowngraded(_log, format, grant, name);
        _granted = grant;
        var mime = json.Text("mime_type") ?? "application/octet-stream";
        var audio = mime.Contains("flac", StringComparison.OrdinalIgnoreCase)
            ? new AudioFormat("FLAC", Hz(Decimal(json, "sampling_rate")), (int?)json.Number("bit_depth"), 2)
            : new AudioFormat("MP3", Channels: 2, Bitrate: 320);
        return new StreamManifest(mime, [url], audio, grant);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "qobuz: asked for format {Asked}, Qobuz grants {Granted} ({Name})")]
    private static partial void LogDowngraded(ILogger log, int asked, string granted, string name);

    private Task<Result<JsonElement, ProviderError>> Get(string path, (string, string)[] query, int offset, int limit,
        string what, CancellationToken cancellationToken) =>
        _session.GetAsync(path, [.. query, .. Page(offset, limit)], what, cancellationToken);

    private static (string, string)[] Page(int offset, int limit) =>
    [
        ("offset", Math.Max(0, offset).ToString(CultureInfo.InvariantCulture)),
        ("limit", Math.Clamp(limit, 1, 100).ToString(CultureInfo.InvariantCulture)),
    ];

    private static IEnumerable<JsonElement> Items(JsonElement? page) => page is { } found ? found.Items() : [];

    // A track; an album's tracks name no album, so `album` is the one they are on.
    private Track? ToTrack(JsonElement json, JsonElement? album = null)
    {
        if (json.Number("id") is not { } id || json.Text("title") is not { } title)
            return null;
        if (json.Text("version") is { } version)
            title = $"{title} ({version})";
        album = json.Get("album") ?? album;
        var artist = json.Get("performer")?.Text("name") ?? album?.Get("artist")?.Text("name");
        // Qobuz streams music; its spoken albums are told by their tracks
        // when queued whole (ExpandAsync).
        var type = MediaTypeClassifier.Classify(new MediaTypeEvidence(Provider: MediaType.Music));
        return new Track(ProviderId, TrackPrefix + Invariant(id), title, artist, AlbumTitle(album),
            json.Number("duration") is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
            ImageOf(album?.Get("image")), FormatOf(json), type.Type, type.Source);
    }

    // The best format Qobuz holds the track in; it plays in that one or in
    // providers.qobuz.quality, whichever is lower.
    private static AudioFormat? FormatOf(JsonElement json) =>
        json.Number("maximum_bit_depth") is { } bits && bits is > 0 and <= 64
            ? new AudioFormat("FLAC", Hz(Decimal(json, "maximum_sampling_rate")), (int)bits, 2)
            : null;

    private Album? ToAlbum(JsonElement json)
    {
        if (AlbumId(json) is not { } id || AlbumTitle(json) is not { } title)
            return null;
        var released = json.Text("release_date_original");
        int? year = released is { Length: >= 4 } && int.TryParse(released.AsSpan(0, 4), NumberStyles.None,
            CultureInfo.InvariantCulture, out var y) ? y : null;
        return new Album(ProviderId, AlbumPrefix + id, title, json.Get("artist")?.Text("name"), year,
            ImageOf(json.Get("image")));
    }

    private static string? AlbumTitle(JsonElement? album) =>
        album?.Text("title") is { } title
            ? album.Value.Text("version") is { } version ? $"{title} ({version})" : title
            : null;

    private Artist? ToArtist(JsonElement json) =>
        json.Number("id") is { } id && json.Text("name") is { } name
            ? new Artist(ProviderId, ArtistPrefix + Invariant(id), name,
                ImageOf(json.Get("image")) ?? ArtworkOf(json.Text("picture")))
            : null;

    // The largest of the sizes Qobuz names.
    private ArtworkRef? ImageOf(JsonElement? image) =>
        image is { ValueKind: JsonValueKind.Object } found
            ? ArtworkOf(found.Text("large") ?? found.Text("extralarge") ?? found.Text("medium") ?? found.Text("small") ??
                found.Text("thumbnail"))
            : null;

    // An image URL of Qobuz's image server, as the path below it.
    private ArtworkRef? ArtworkOf(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;
        var root = _endpoints.Images;
        if (uri.Scheme is not ("http" or "https") || !string.Equals(uri.Host, root.Host, StringComparison.OrdinalIgnoreCase) ||
            !uri.AbsolutePath.StartsWith(root.AbsolutePath, StringComparison.Ordinal))
            return null;
        var path = uri.AbsolutePath[root.AbsolutePath.Length..];
        return IsImagePath(path) ? new ArtworkRef(ProviderId, path) : null;
    }

    // A path below the image server: plain segments, an image file. Anything
    // else never reaches a URL.
    private static bool IsImagePath(string path) =>
        path.Length is > 4 and <= 200 &&
        path.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or '/') &&
        !path.Split('/').Any(s => s.Length == 0 || s is "." or "..") &&
        (path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".png", StringComparison.OrdinalIgnoreCase));

    private static string? AlbumId(JsonElement json) => json.Text("id") is { } id && IsAlbumId(id) ? id : null;

    // Qobuz's album ids: letters and digits.
    private static bool IsAlbumId(string text) => text.Length is >= 1 and <= 64 && text.All(char.IsAsciiLetterOrDigit);

    private static long? IdOf(string itemId, string prefix) =>
        itemId.StartsWith(prefix, StringComparison.Ordinal) &&
        long.TryParse(itemId.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? id
            : null;

    // Qobuz names sample rates in kHz (44.1, 96).
    private static double? Decimal(JsonElement json, string name) =>
        json.Get(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var number) ? number : null;

    private static int? Hz(double? kHz) => kHz is > 0 and < 10_000 ? (int)Math.Round(kHz.Value * 1000) : null;

    private static int FormatId(QobuzQuality quality) => quality switch
    {
        QobuzQuality.Mp3 => 5,
        QobuzQuality.Lossless => 6,
        QobuzQuality.HiRes96 => 7,
        QobuzQuality.HiRes192 => 27,
        _ => throw new ArgumentOutOfRangeException(nameof(quality)),
    };

    private static string Invariant(long id) => id.ToString(CultureInfo.InvariantCulture);
}
