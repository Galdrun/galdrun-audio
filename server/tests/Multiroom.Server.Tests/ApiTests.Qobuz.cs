using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Web;
using Microsoft.Extensions.Logging.Abstractions;
using Multiroom.Server.Providers;
using Multiroom.Server.Providers.Qobuz;
using Multiroom.Server.Providers.Streaming;

namespace Multiroom.Server.Tests;

public sealed partial class ApiTests
{
    [Fact]
    public async Task Qobuz_signs_in_on_its_page_by_the_callback_or_a_pasted_address()
    {
        const string token = "api-token";
        await using var qobuz = await FakeQobuz.StartAsync();
        await StartAsync($$""", "token": "{{token}}" """, services: services => services.ReplaceProvider(QobuzProvider.ProviderId, _ =>
        {
            var provider = new QobuzProvider(new QobuzSettings(FakeQobuz.AppId, FakeQobuz.AppSecret, QobuzQuality.Lossless, 1024 * 1024,
                    FakeQobuz.PrivateKey),
                new StreamingSettings(TrackBuffer.Memory, StreamingSettings.DefaultWindowBytes, Path.Combine(_dir.Path, "streams")),
                Path.Combine(_dir.Path, "qobuz"), NullLogger.Instance, qobuz.Endpoints);
            provider.Start();
            return provider;
        }));
        Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal("authRequired", (await Ok(HttpMethod.Get, "providers/qobuz/login"))["state"]!.GetValue<string>());
        await Refused(HttpMethod.Post, "providers/qobuz/login", """{"redirectUri":"not a url"}""", HttpStatusCode.BadRequest, "invalidArgument");

        // Without a redirect, Qobuz's page returns to this server's callback,
        // which a browser reaches with no bearer token.
        var start = await Ok(HttpMethod.Post, "providers/qobuz/login");
        var back = new Uri(HttpUtility.ParseQueryString(new Uri(start["authorizeUrl"]!.GetValue<string>()).Query)["redirect_url"]!);
        Assert.StartsWith(new Uri(Http.BaseAddress!, "providers/qobuz/login/callback?state=").AbsoluteUri, back.AbsoluteUri, StringComparison.Ordinal);
        using var browser = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        using (var forged = await browser.GetAsync(new Uri(back.AbsoluteUri.Split('?')[0] + $"?state=forged&code_autorisation={FakeQobuz.Code}"), Ct))
            Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        start = await Ok(HttpMethod.Post, "providers/qobuz/login");
        back = new Uri(HttpUtility.ParseQueryString(new Uri(start["authorizeUrl"]!.GetValue<string>()).Query)["redirect_url"]!);
        using (var landed = await browser.GetAsync(new Uri($"{back.AbsoluteUri}&code_autorisation={FakeQobuz.Code}"), Ct))
        {
            var text = await landed.Content.ReadAsStringAsync(Ct);
            Assert.True(landed.StatusCode == HttpStatusCode.OK, text);
            Assert.Equal("ready", JsonNode.Parse(text)!["state"]!.GetValue<string>());
            Assert.DoesNotContain(qobuz.Token!, text, StringComparison.Ordinal);
        }

        // The address pasted into the app, for a redirect Qobuz does not reach.
        await Refused(HttpMethod.Post, "providers/qobuz/login/complete", """{"code":"https://play.qobuz.com/discover"}""",
            HttpStatusCode.BadRequest, "invalidArgument");
        var ready = await Ok(HttpMethod.Post, "providers/qobuz/login/complete",
            $$"""{"code":"https://play.qobuz.com/discover?code_autorisation={{FakeQobuz.Code}}"}""");
        Assert.Equal("ready", ready["state"]!.GetValue<string>());
        var status = (await Ok(HttpMethod.Get, "providers/qobuz/login")).ToJsonString();
        Assert.DoesNotContain(qobuz.Token!, status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Qobuz_without_an_app_in_the_config_is_not_there()
    {
        await StartAsync();
        await Refused(HttpMethod.Get, "providers/qobuz/login", HttpStatusCode.NotFound, "notFound");
    }
}
