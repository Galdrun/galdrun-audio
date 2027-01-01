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
// print the app secret (rule 7). An empty app id is none: one
// entered later is used; the secret signs the file URL requests, the private key trades a
// sign-in's code for the user token (null: the account cannot be signed in).
public sealed class QobuzSettings(string appId, string appSecret, QobuzQuality quality, long artworkCacheBytes,
    string? privateKey = null)
{
    public const long DefaultArtworkCacheBytes = 64L * 1024 * 1024;
    public const long MinimumArtworkCacheBytes = 1024 * 1024;

    public string AppId { get; } = appId;

    public string AppSecret { get; } = appSecret;

    public string? PrivateKey { get; } = privateKey;

    public QobuzQuality Quality { get; } = quality;

    public long ArtworkCacheBytes { get; } = artworkCacheBytes;
}

// Where Qobuz is: its API, its images and the page the owner signs in on.
// Only a test points these anywhere else.
public sealed record QobuzEndpoints(Uri Api, Uri Images, Uri SignIn)
{
    public static QobuzEndpoints Default { get; } = new(
        new Uri("https://www.qobuz.com/api.json/0.2/"),
        new Uri("https://static.qobuz.com/images/"),
        new Uri("https://www.qobuz.com/signin/oauth"));
}
