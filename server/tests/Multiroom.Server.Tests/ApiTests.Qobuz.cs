using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Multiroom.Server.Providers;
using Multiroom.Server.Providers.Qobuz;
using Multiroom.Server.Providers.Streaming;

namespace Multiroom.Server.Tests;

public sealed partial class ApiTests
{
    [Fact]
    public async Task Qobuz_signs_in_by_email_and_password_and_answers_neither()
    {
        await using var qobuz = await FakeQobuz.StartAsync();
        await StartAsync(services: services => services.AddProvider(QobuzProvider.ProviderId, _ =>
        {
            var provider = new QobuzProvider(new QobuzSettings(FakeQobuz.AppId, FakeQobuz.AppSecret, QobuzQuality.Lossless, 1024 * 1024),
                new StreamingSettings(TrackBuffer.Memory, StreamingSettings.DefaultWindowBytes, Path.Combine(_dir.Path, "streams")),
                Path.Combine(_dir.Path, "qobuz"), NullLogger.Instance, qobuz.Endpoints);
            provider.Start();
            return provider;
        }));
        Assert.Equal("authRequired", (await Ok(HttpMethod.Get, "providers/qobuz/login"))["state"]!.GetValue<string>());
        await Refused(HttpMethod.Post, "providers/qobuz/login", $$"""{ "email": "{{FakeQobuz.Email}}", "password": "wrong" }""",
            HttpStatusCode.BadRequest, "invalidArgument");
        var ready = await Ok(HttpMethod.Post, "providers/qobuz/login",
            $$"""{ "email": "{{FakeQobuz.Email}}", "password": "{{FakeQobuz.Password}}" }""");
        Assert.Equal("ready", ready["state"]!.GetValue<string>());
        var status = (await Ok(HttpMethod.Get, "providers/qobuz/login")).ToJsonString();
        Assert.DoesNotContain(FakeQobuz.Password, status, StringComparison.Ordinal);
        Assert.DoesNotContain(qobuz.Token!, status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Qobuz_without_an_app_in_the_config_is_not_there()
    {
        await StartAsync();
        await Refused(HttpMethod.Get, "providers/qobuz/login", HttpStatusCode.NotFound, "notFound");
    }
}
