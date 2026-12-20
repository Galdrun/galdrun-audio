using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Multiroom.Server.Abstractions;
using Multiroom.Server.Providers.Qobuz;

namespace Multiroom.Server.Web.Api;

// Where Qobuz's page returns the browser: the app's chosen address of this
// server's callback; without one, the callback as this machine reaches it.
public sealed record QobuzLoginStartRequest(string? RedirectUri = null);

// The code Qobuz returned, or the whole address it returned to, as the owner
// pasted it. Prints without it (rule 7).
public sealed record QobuzLoginCompleteRequest(string Code)
{
    public override string ToString() => nameof(QobuzLoginCompleteRequest);
}

// Signing in to Qobuz on Qobuz's own page, as its web player does: started
// here, opened by the app, completed by the callback (which alone takes no
// bearer token: its state authorises it) or by the code pasted into the app.
// The app it signs in through is the config file's (providers.qobuz), never
// set here; without one there is no provider and these answer notFound.
public sealed partial class ApiEndpoint
{
    private const string QobuzCallbackPath = "/api/v1/providers/qobuz/login/callback";

    private void MapQobuz(WebApplication app)
    {
        app.MapPost("/api/v1/providers/qobuz/login", async (HttpContext c) =>
        {
            var qobuz = providers.Get<QobuzProvider>(QobuzProvider.ProviderId);
            if (!qobuz.IsSuccess)
                return Error(qobuz.Failure);
            var body = await ApiJson.ReadAsync<QobuzLoginStartRequest>(c.Request, optional: true, c.RequestAborted)
                .ConfigureAwait(false);
            if (!body.IsSuccess)
                return Error(body.Failure);
            Uri redirect;
            if (body.Value?.RedirectUri is { } text)
            {
                if (!Uri.TryCreate(text, UriKind.Absolute, out var given))
                    return Error(Result.Fail(ProviderError.InvalidArgument, "redirectUri: an absolute http or https URL"));
                redirect = given;
            }
            else
            {
                redirect = LocalUri(QobuzCallbackPath);
            }
            return Answer(qobuz.Value.StartLogin(redirect));
        });
        app.MapPost("/api/v1/providers/qobuz/login/complete", (Delegate)((HttpContext c) =>
        {
            var qobuz = providers.Get<QobuzProvider>(QobuzProvider.ProviderId);
            return qobuz.IsSuccess
                ? WithBody<QobuzLoginCompleteRequest, ProviderStatus, ProviderError>(c,
                    r => qobuz.Value.CompleteLoginAsync(null, QobuzProvider.CodeIn(r.Code), c.RequestAborted))
                : Task.FromResult(Error(qobuz.Failure));
        }));
        // Qobuz's redirect: ?state (ours) and ?code_autorisation.
        app.MapGet(QobuzCallbackPath, async (HttpContext c) =>
        {
            var qobuz = providers.Get<QobuzProvider>(QobuzProvider.ProviderId);
            var query = c.Request.Query;
            return qobuz.IsSuccess
                ? Answer(await qobuz.Value.CompleteLoginAsync(query["state"].ToString(),
                    query[QobuzProvider.CodeParameter].ToString(), c.RequestAborted).ConfigureAwait(false))
                : Error(qobuz.Failure);
        });
        app.MapGet("/api/v1/providers/qobuz/login", async (HttpContext c) =>
        {
            var qobuz = providers.Get<QobuzProvider>(QobuzProvider.ProviderId);
            return qobuz.IsSuccess ? Json(await qobuz.Value.GetStatusAsync(c.RequestAborted).ConfigureAwait(false)) : Error(qobuz.Failure);
        });
    }
}
