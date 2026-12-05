namespace Multiroom.Server.Providers.Qobuz;

// The formats Qobuz's file URL names by format id: MP3 320 (5), FLAC 16/44.1
// (6), FLAC 24 up to 96 kHz (7) and FLAC 24 above (27). A track not held in
// the format asked for comes in the best one below it.
public enum QobuzQuality
{
    Mp3,
    Lossless,
    HiRes96,
    HiRes192,
}

// providers.qobuz, resolved. A class, not a record: a record's ToString would
// print the app secret (rule 7). The provider is registered only with an
// app id; the secret signs the file URL requests.
public sealed class QobuzSettings(string appId, string appSecret, QobuzQuality quality, long artworkCacheBytes)
{
    public const long DefaultArtworkCacheBytes = 64L * 1024 * 1024;
    public const long MinimumArtworkCacheBytes = 1024 * 1024;

    public string AppId { get; } = appId;

    public string AppSecret { get; } = appSecret;

    public QobuzQuality Quality { get; } = quality;

    public long ArtworkCacheBytes { get; } = artworkCacheBytes;
}

// Where Qobuz is. Only a test points these anywhere else.
public sealed record QobuzEndpoints(Uri Api, Uri Images)
{
    public static QobuzEndpoints Default { get; } = new(
        new Uri("https://www.qobuz.com/api.json/0.2/"),
        new Uri("https://static.qobuz.com/images/"));
}
