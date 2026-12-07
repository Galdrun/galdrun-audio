using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Multiroom.Server.Providers.Qobuz;

namespace Multiroom.Server.Tests;

// Qobuz in process: the parts of www.qobuz.com/api.json/0.2 the provider
// reads, a CDN and the image server, on one loopback port. The JSON is shaped
// as Qobuz answers, cut down, with the account's data made up.
//
// Album "a1" holds AlbumTracks tracks (ids 1001...), the last one not
// streamable. Track 1001's stream is TrackBytes, served with ranges; track
// 1002 is answered as a preview only.
internal sealed class FakeQobuz : IAsyncDisposable
{
    public const string AppId = "fixture-app";
    public const string AppSecret = "fixture-secret";
    public const string Email = "listener@example.test";
    public const string Password = "pass-word";
    public const long UserId = 4711;
    public const string Cover = "covers/a1/a1_600.jpg";
    public const int AlbumTracks = 3;

    private readonly WebApplication _app;
    private volatile string? _valid;
    private int _issued;
    private int _images;

    private FakeQobuz(WebApplication app, Uri baseUri)
    {
        _app = app;
        BaseUri = baseUri;
    }

    public Uri BaseUri { get; }

    public QobuzEndpoints Endpoints => new(new Uri(BaseUri, "api/"), new Uri(BaseUri, "images/"));

    public static byte[] TrackBytes { get; } = [.. Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7))];

    public string? Token => _valid;

    public int ImageFetches => Volatile.Read(ref _images);

    // Every login form, and every file URL request's query.
    public ConcurrentQueue<Dictionary<string, string>> Logins { get; } = new();

    public ConcurrentQueue<Dictionary<string, string>> FileUrls { get; } = new();

    public static async Task<FakeQobuz> StartAsync()
    {
        FakeQobuz? fake = null;
        var (app, uri) = await FixtureHttp.StartAsync(context => fake!.HandleAsync(context));
        fake = new FakeQobuz(app, uri);
        return fake;
    }

    // Qobuz ends the sign-in: the token stops working.
    public void Revoke() => _valid = null;

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    // Qobuz's own protocol: the password's and the signature's digest.
#pragma warning disable CA5351
    public static string Md5(string text) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));
#pragma warning restore CA5351

    private async Task HandleAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "";
        if (path.StartsWith("/api/", StringComparison.Ordinal))
            await ApiAsync(context, path["/api/".Length..]);
        else if (path == "/cdn/t1001")
            await CdnAsync(context);
        else if (path == "/images/" + Cover)
        {
            Interlocked.Increment(ref _images);
            context.Response.ContentType = "image/jpeg";
            await context.Response.Body.WriteAsync(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9 });
        }
        else
            context.Response.StatusCode = 404;
    }

    private async Task ApiAsync(HttpContext context, string path)
    {
        if (context.Request.Headers["X-App-Id"] != AppId)
        {
            await Error(context, 400, "Invalid or missing app_id parameter");
            return;
        }
        if (path == "user/login")
        {
            var form = (await context.Request.ReadFormAsync()).ToDictionary(f => f.Key, f => f.Value.ToString());
            Logins.Enqueue(form);
            if (form.GetValueOrDefault("email") != Email || form.GetValueOrDefault("password") != Md5(Password))
            {
                await Error(context, 401, "Invalid username/email and password combination");
                return;
            }
            _valid = $"user-token-{Interlocked.Increment(ref _issued)}";
            await Json(context, new
            {
                user = new
                {
                    id = UserId, country_code = "DE",
                    credential = new { parameters = new { short_label = "Studio", hires_streaming = true } },
                },
                user_auth_token = _valid,
            });
            return;
        }
        if (_valid is null || context.Request.Headers["X-User-Auth-Token"] != _valid)
        {
            await Error(context, 401, "User authentication is required.");
            return;
        }

        var q = context.Request.Query;
        var offset = int.Parse(q["offset"].FirstOrDefault() ?? "0", CultureInfo.InvariantCulture);
        var limit = int.Parse(q["limit"].FirstOrDefault() ?? "50", CultureInfo.InvariantCulture);
        switch (path)
        {
            case "catalog/search":
                await Json(context, new
                {
                    tracks = Page([Track(1001, withAlbum: true)], 0, 10),
                    albums = Page([Album()], 0, 10),
                    artists = Page([new { id = 55, name = "Miles", image = new { large = Image(Cover) } }], 0, 10),
                    playlists = Page([new { id = 77, name = "Late night", tracks_count = 2, images300 = new[] { Image(Cover) } }], 0, 10),
                });
                break;
            case "album/get" when q["album_id"] == "a1":
                await Json(context, Album(Page([.. Enumerable.Range(0, AlbumTracks).Select(i => Track(1001 + i))], offset, limit)));
                break;
            case "playlist/get" when q["playlist_id"] == "77":
                await Json(context, new { id = 77, name = "Late night", tracks = Page([Track(1001, withAlbum: true)], offset, limit) });
                break;
            case "favorite/getUserFavorites" when q["type"] == "tracks":
                await Json(context, new { tracks = Page([Track(1001, withAlbum: true)], offset, limit) });
                break;
            case "track/get" when q["track_id"] == "1001":
                await Json(context, Track(1001));
                break;
            case "track/getFileUrl":
                await FileUrlAsync(context);
                break;
            default:
                await Error(context, 404, "No result matching given argument");
                break;
        }
    }

    private async Task FileUrlAsync(HttpContext context)
    {
        var q = context.Request.Query.ToDictionary(p => p.Key, p => p.Value.ToString());
        FileUrls.Enqueue(q);
        var signature = Md5($"trackgetFileUrlformat_id{q["format_id"]}intentstreamtrack_id{q["track_id"]}{q["request_ts"]}{AppSecret}");
        if (q.GetValueOrDefault("request_sig") != signature)
        {
            await Error(context, 400, "Invalid Request Signature parameter (request_sig)");
            return;
        }
        await Json(context, q["track_id"] switch
        {
            "1001" => (object)new
            {
                track_id = 1001, format_id = 6, mime_type = "audio/flac", sampling_rate = 44.1, bit_depth = 16,
                url = new Uri(BaseUri, "cdn/t1001?sig=signed-secret").ToString(),
            },
            _ => new { track_id = 1002, format_id = 5, mime_type = "audio/mpeg", sample = true, url = new Uri(BaseUri, "cdn/preview").ToString() },
        });
    }

    private static async Task CdnAsync(HttpContext context)
    {
        var data = TrackBytes;
        context.Response.Headers.AcceptRanges = "bytes";
        context.Response.ContentType = "audio/flac";
        if (context.Request.Headers.Range.FirstOrDefault() is { } range && range.StartsWith("bytes=", StringComparison.Ordinal))
        {
            var parts = range["bytes=".Length..].Split('-');
            var start = long.Parse(parts[0], CultureInfo.InvariantCulture);
            var end = parts[1].Length == 0 ? data.Length - 1 : Math.Min(long.Parse(parts[1], CultureInfo.InvariantCulture), data.Length - 1);
            context.Response.StatusCode = 206;
            context.Response.Headers.ContentRange = $"bytes {start}-{end}/{data.Length}";
            context.Response.ContentLength = end - start + 1;
            await context.Response.Body.WriteAsync(data.AsMemory((int)start, (int)(end - start + 1)));
            return;
        }
        context.Response.ContentLength = data.Length;
        await context.Response.Body.WriteAsync(data);
    }

    private string Image(string path) => new Uri(BaseUri, "images/" + path).ToString();

    private object Album(object? tracks = null) => new
    {
        id = "a1", title = "Kind of Blue", artist = new { id = 55, name = "Miles" }, release_date_original = "1959-08-17",
        tracks_count = AlbumTracks, image = new { small = Image("covers/a1/a1_230.jpg"), large = Image(Cover) }, tracks,
    };

    // A track as Qobuz lists it; on an album's own page without the album.
    private object Track(long id, bool withAlbum = false) => new
    {
        id, title = $"Track {id}", duration = 300, performer = new { id = 55, name = "Miles" },
        maximum_bit_depth = 24, maximum_sampling_rate = 96.0,
        streamable = id != 1000 + AlbumTracks,
        album = withAlbum ? new { id = "a1", title = "Kind of Blue", image = new { large = Image(Cover) } } : null,
    };

    private static object Page(object[] items, int offset, int limit) =>
        new { offset, limit, total = items.Length, items = items.Skip(offset).Take(limit) };

    private static Task Json(HttpContext context, object value)
    {
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsync(JsonSerializer.Serialize(value));
    }

    private static Task Error(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        return Json(context, new { status = "error", code = status, message });
    }
}
