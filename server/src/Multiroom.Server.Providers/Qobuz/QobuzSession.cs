using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Multiroom.Server.Abstractions;
using Multiroom.Server.Providers.Tidal;

namespace Multiroom.Server.Providers.Qobuz;

// What Qobuz granted at sign-in: the user token every call carries, the
// account's user id and country, and its plan's name ("Studio"; null when the
// account holds no streaming subscription).
internal sealed record QobuzToken(string UserAuthToken, long UserId, string? CountryCode, string? Plan);

// A sign-in started: the Qobuz page to open, and when its state lapses.
public sealed record QobuzLoginStart(Uri AuthorizeUrl, DateTimeOffset ExpiresAt);

// The account is linked by signing in once on Qobuz's own page, as Qobuz's
// web player does: the page returns the browser to the redirect with
// ?code_autorisation=, the code is traded (with the app's private key) for
// the user token, and only that token is kept, in `tokenPath`, readable by
// this account only. The redirect carries a single-use state of ours, which
// alone authorises the callback. Qobuz's token does not expire on a clock;
// one Qobuz refuses (401) is forgotten, and the owner signs in again.
//
// No code, token, private key, app secret or signed URL goes in a message or
// a log line (rule 7).
internal sealed partial class QobuzSession
{
    private readonly HttpClient _http;
    private readonly QobuzSettings _settings;
    private readonly QobuzEndpoints _endpoints;
    private readonly string _tokenPath;
    private readonly ILogger _log;
    public static readonly TimeSpan LoginLifetime = TimeSpan.FromMinutes(10);
    public const string CodeParameter = "code_autorisation";
    private const string SignIn = "sign in on Qobuz's page (POST /api/v1/providers/qobuz/login)";

    private volatile QobuzToken? _token;
    private volatile string _waiting = SignIn;
    private volatile Pending? _pending;

    public QobuzSession(HttpClient http, QobuzSettings settings, QobuzEndpoints endpoints, string tokenPath, ILogger log)
    {
        _http = http;
        _settings = settings;
        _endpoints = endpoints;
        _tokenPath = tokenPath;
        _log = log;
    }

    public QobuzToken? Token => _token;

    // Why there is no token: the AuthRequired detail.
    public string Waiting => _waiting;

    public void Start() => _token = Load();

    // A new sign-in: Qobuz's page, returning to `redirect` with our state
    // (an earlier sign-in's state stops counting).
    public Result<QobuzLoginStart, ProviderError> StartLogin(Uri redirect)
    {
        if (_settings.PrivateKey is null)
            return Result.Fail(ProviderError.InvalidArgument, "providers.qobuz.privateKey is not set in the config file; a Qobuz sign-in needs it");
        if (!redirect.IsAbsoluteUri || redirect.Scheme is not ("http" or "https"))
            return Result.Fail(ProviderError.InvalidArgument, "redirectUri: an absolute http or https URL");
        var state = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var until = DateTimeOffset.UtcNow + LoginLifetime;
        _pending = new Pending(state, until);
        var back = new UriBuilder(redirect);
        back.Query = (back.Query.Length > 1 ? back.Query[1..] + "&" : "") + $"state={state}";
        var url = new UriBuilder(_endpoints.SignIn)
        {
            Query = $"ext_app_id={Uri.EscapeDataString(_settings.AppId)}&redirect_url={Uri.EscapeDataString(back.Uri.AbsoluteUri)}",
        };
        return new QobuzLoginStart(url.Uri, until);
    }

    // The code from what the owner pasted: the address Qobuz returned to, or
    // the code alone. Null when there is none.
    public static string? CodeIn(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return text.Any(char.IsWhiteSpace) ? null : text;
        foreach (var pair in uri.Query.TrimStart('?').Split('&'))
        {
            var at = pair.IndexOf('=', StringComparison.Ordinal);
            if (at > 0 && pair[..at] == CodeParameter && pair[(at + 1)..] is { Length: > 0 } code)
                return Uri.UnescapeDataString(code);
        }
        return null;
    }

    // Trades a sign-in's code for the user token. `state` is the redirect's
    // (the callback, which takes no bearer token); null when the caller is
    // authorised otherwise (a pasted code). Either way the started sign-in
    // is used up.
    public async Task<Result<QobuzToken, ProviderError>> CompleteLoginAsync(string? state, string? code,
        CancellationToken cancellationToken)
    {
        var pending = Interlocked.Exchange(ref _pending, null);
        if (state is not null && (pending is null || pending.Until < DateTimeOffset.UtcNow
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(pending.State))))
        {
            return Result.Fail(ProviderError.InvalidArgument, "this Qobuz sign-in is unknown or has expired; start it again");
        }
        if (_settings.PrivateKey is not { } privateKey)
            return Result.Fail(ProviderError.InvalidArgument, "providers.qobuz.privateKey is not set in the config file; a Qobuz sign-in needs it");
        if (string.IsNullOrWhiteSpace(code))
            return Result.Fail(ProviderError.InvalidArgument, $"no Qobuz sign-in code ({CodeParameter})");

        var query = $"code={Uri.EscapeDataString(code)}&private_key={Uri.EscapeDataString(privateKey)}";
        using var callback = new HttpRequestMessage(HttpMethod.Get, new Uri(_endpoints.Api, $"oauth/callback?{query}"));
        var granted = await ExchangeAsync(callback, null, cancellationToken).ConfigureAwait(false);
        if (granted.Status is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest && granted.Json is not null)
            return Result.Fail(ProviderError.InvalidArgument, $"Qobuz refused the sign-in code: {granted.Error}");
        if (granted.Status != HttpStatusCode.OK || granted.Json is not { } grant)
            return Result.Fail(ProviderError.Unavailable, $"cannot sign in to Qobuz: {granted.Error ?? $"HTTP {(int)granted.Status}"}");
        if (grant.Text("token") is not { } first)
            return Result.Fail(ProviderError.Failed, "Qobuz's sign-in answer has no token");

        // The account behind the token, as the web player reads it next.
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_endpoints.Api, "user/login?extra=partner"));
        using var empty = new FormUrlEncodedContent([]);
        request.Content = empty;
        var answer = await ExchangeAsync(request, new QobuzToken(first, 0, null, null), cancellationToken).ConfigureAwait(false);
        if (answer.Status != HttpStatusCode.OK || answer.Json is not { } json)
            return Result.Fail(ProviderError.Unavailable, $"cannot read the Qobuz account: {answer.Error ?? $"HTTP {(int)answer.Status}"}");
        var user = json.Get("user");
        var token = json.Text("user_auth_token") ?? first;
        if (user?.Number("id") is not { } userId)
            return Result.Fail(ProviderError.Failed, "Qobuz's account answer has no user");
        var parameters = user.Value.Get("credential")?.Get("parameters");
        var plan = parameters is { } p ? p.Text("short_label") ?? p.Text("label") ?? "subscribed" : null;
        var linked = new QobuzToken(token, userId, user.Value.Text("country_code"), plan);
        Save(linked);
        _token = linked;
        _waiting = "";
        LogAuthorized(_log, userId, plan ?? "no streaming subscription");
        return linked;
    }

    // GET <api>/<path>?<query>, with the app id and the user token. `what`
    // names the item in a failure.
    public async Task<Result<JsonElement, ProviderError>> GetAsync(string path,
        IReadOnlyList<(string Key, string Value)> query, string what, CancellationToken cancellationToken)
    {
        var token = _token;
        if (token is null)
            return Result.Fail(ProviderError.Unavailable, $"{what}: Qobuz is not signed in; {_waiting}");
        var text = string.Join('&', query.Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value)}"));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_endpoints.Api, text.Length == 0 ? path : $"{path}?{text}"));
        var answer = await ExchangeAsync(request, token, cancellationToken).ConfigureAwait(false);
        if (answer.Status == HttpStatusCode.OK && answer.Json is { } json)
            return json;
        if (answer.Status == HttpStatusCode.Unauthorized)
            Forget(token);
        var detail = answer.Error ?? $"Qobuz answered HTTP {(int)answer.Status}";
        return Result.Fail(answer.Status switch
        {
            HttpStatusCode.NotFound => ProviderError.NotFound,
            HttpStatusCode.OK => ProviderError.Failed,
            0 or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests => ProviderError.Unavailable,
            >= HttpStatusCode.InternalServerError => ProviderError.Unavailable,
            _ => ProviderError.Failed,
        }, $"{what}: {detail}");
    }

    // track/getFileUrl, signed with the app secret over the request's
    // method, parameters and time.
    public Task<Result<JsonElement, ProviderError>> FileUrlAsync(long trackId, int formatId, string what,
        CancellationToken cancellationToken)
    {
        var id = trackId.ToString(CultureInfo.InvariantCulture);
        var format = formatId.ToString(CultureInfo.InvariantCulture);
        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var signature = Md5($"trackgetFileUrlformat_id{format}intentstreamtrack_id{id}{time}{_settings.AppSecret}");
        return GetAsync("track/getFileUrl",
            [("track_id", id), ("format_id", format), ("intent", "stream"), ("request_ts", time), ("request_sig", signature)],
            what, cancellationToken);
    }

    // Only the token Qobuz refused: a sign-in since then stays.
    private void Forget(QobuzToken refused)
    {
        if (!ReferenceEquals(Interlocked.CompareExchange(ref _token, null, refused), refused))
            return;
        _waiting = $"Qobuz ended the sign-in; {SignIn}";
        LogForgotten(_log);
        try
        {
            File.Delete(_tokenPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogTokenFileFailed(_log, _tokenPath, e.Message);
        }
    }

    // Status 0: no answer at all, with Error saying why. Error is otherwise
    // Qobuz's own message, when its answer has one.
    private async Task<Answer> ExchangeAsync(HttpRequestMessage request, QobuzToken? token,
        CancellationToken cancellationToken)
    {
        request.Headers.Add("X-App-Id", _settings.AppId);
        if (token is not null)
            request.Headers.Add("X-User-Auth-Token", token.UserAuthToken);
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            JsonElement? json = null;
            if (body.Length > 0)
            {
                try
                {
                    using var document = JsonDocument.Parse(body);
                    json = document.RootElement.Clone();
                }
                catch (JsonException)
                {
                    if (response.IsSuccessStatusCode)
                        return new Answer(HttpStatusCode.OK, null, "Qobuz's answer is not JSON");
                }
            }
            var message = response.IsSuccessStatusCode ? null : json?.Text("message");
            return new Answer(response.StatusCode, json,
                message is null ? null : $"Qobuz answered HTTP {(int)response.StatusCode}: {message}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new Answer(0, null, "Qobuz did not answer in time");
        }
        catch (HttpRequestException e)
        {
            return new Answer(0, null, $"Qobuz cannot be reached ({e.HttpRequestError})");
        }
    }

    private QobuzToken? Load()
    {
        if (!File.Exists(_tokenPath))
            return null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(_tokenPath));
            var root = document.RootElement;
            // Signed in through another app: its token is not this one's.
            if (root.Text("appId") != _settings.AppId)
                return null;
            if (root.Text("userAuthToken") is { } token && root.Number("userId") is { } user)
                return new QobuzToken(token, user, root.Text("countryCode"), root.Text("plan"));
            LogTokenFileFailed(_log, _tokenPath, "it is incomplete");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            LogTokenFileFailed(_log, _tokenPath, e.Message);
        }
        return null;
    }

    // Written whole, readable by this account only. A failure is logged: the
    // token still works until this process ends.
    private void Save(QobuzToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?>
        {
            ["appId"] = _settings.AppId,
            ["userAuthToken"] = token.UserAuthToken,
            ["userId"] = token.UserId,
            ["countryCode"] = token.CountryCode,
            ["plan"] = token.Plan,
        });
        try
        {
            OwnerOnlyFile.Write(_tokenPath, bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogTokenFileFailed(_log, _tokenPath, e.Message);
        }
    }

    // Qobuz's protocol names MD5 for the request signature;
    // nothing here relies on it for security.
#pragma warning disable CA5351
    private static string Md5(string text) =>
        Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));
#pragma warning restore CA5351

    [LoggerMessage(Level = LogLevel.Information, Message = "qobuz: signed in as user {UserId} ({Plan})")]
    private static partial void LogAuthorized(ILogger log, long userId, string plan);

    [LoggerMessage(Level = LogLevel.Warning, Message = "qobuz: the user token was refused; the sign-in is forgotten")]
    private static partial void LogForgotten(ILogger log);

    [LoggerMessage(Level = LogLevel.Warning, Message = "qobuz: token file {Path}: {Reason}")]
    private static partial void LogTokenFileFailed(ILogger log, string path, string reason);

    private readonly record struct Answer(HttpStatusCode Status, JsonElement? Json, string? Error);

    private sealed record Pending(string State, DateTimeOffset Until)
    {
        public override string ToString() => nameof(Pending);
    }
}
