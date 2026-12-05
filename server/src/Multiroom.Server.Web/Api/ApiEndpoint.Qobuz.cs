using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Multiroom.Server.Abstractions;
using Multiroom.Server.Providers.Qobuz;

namespace Multiroom.Server.Web.Api;

// Qobuz's account by email and password, in the body, never a URL. Both go
// to Qobuz and are not kept; the request prints without them (rule 7).
public sealed record QobuzLoginRequest(string Email, string Password)
{
    public override string ToString() => nameof(QobuzLoginRequest);
}

// Signing in to Qobuz. The app it signs in through is the config file's
// (providers.qobuz), never set here; without one there is no provider and
// these answer notFound.
public sealed partial class ApiEndpoint
{
    private void MapQobuz(WebApplication app)
    {
        app.MapPost("/api/v1/providers/qobuz/login", (Delegate)((HttpContext c) =>
        {
            var qobuz = providers.Get<QobuzProvider>(QobuzProvider.ProviderId);
            return qobuz.IsSuccess
                ? WithBody<QobuzLoginRequest, ProviderStatus, ProviderError>(c,
                    r => qobuz.Value.LoginAsync(r.Email, r.Password, c.RequestAborted))
                : Task.FromResult(Error(qobuz.Failure));
        }));
        app.MapGet("/api/v1/providers/qobuz/login", async (HttpContext c) =>
        {
            var qobuz = providers.Get<QobuzProvider>(QobuzProvider.ProviderId);
            return qobuz.IsSuccess ? Json(await qobuz.Value.GetStatusAsync(c.RequestAborted).ConfigureAwait(false)) : Error(qobuz.Failure);
        });
    }
}
