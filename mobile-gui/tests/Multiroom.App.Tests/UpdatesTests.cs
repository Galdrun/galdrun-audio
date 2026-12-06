using System.Net;
using Multiroom.App.Api;

namespace Multiroom.App.Tests;

public sealed class UpdatesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_server_and_each_online_client_show_their_state_and_update_after_a_second_tap()
    {
        var sent = new List<string>();
        using var api = new MultiroomClient("http://fake", handler: new FakeHttp((r, _) =>
        {
            var path = r.RequestUri!.AbsolutePath;
            if (r.Method == HttpMethod.Post) { sent.Add($"POST {path}"); return Task.FromResult(FakeHttp.Json("""{"client":"c3","version":"0.1.0","target":"linux-armv7","supported":true,"latest":"v0.2.0","available":true,"updating":true}""")); }
            return Task.FromResult(path switch
            {
                "/api/v1/server/update" => FakeHttp.Json("""{"version":"0.1.0+afa29f0","coreVersion":"0.1.0","target":"windows-x64","supported":true,"available":false,"updating":false}"""),
                "/api/v1/clients/updates" => FakeHttp.Json("""[{"client":"c3","version":"0.1.0","target":"linux-armv7","supported":true,"latest":"v0.2.0","available":true,"trial":false,"updating":false},{"client":"pc","version":"0.1.0","target":"windows-x64","supported":false,"reason":"no package for this device","available":false,"updating":false}]"""),
                _ => FakeHttp.Json("""{"error":"notFound","message":"no"}""", HttpStatusCode.NotFound),
            });
        }));
        var updates = new UpdatesViewModel(a => a(api, Ct), () => api, id => id == "c3" ? "Kitchen" : id);
        await updates.LoadAsync();
        Assert.Equal(["Galdrun server", "Kitchen", "pc"], updates.Rows.Select(r => r.Title));
        var server = updates.Rows[0];
        Assert.Equal("windows-x64 · v0.1.0 · core v0.1.0", server.Detail); Assert.Equal("Up to date", server.State); Assert.False(server.CanUpdate);
        var kitchen = updates.Rows[1];
        Assert.Equal("v0.2.0 available", kitchen.State); Assert.True(kitchen.CanUpdate);
        Assert.Equal("no package for this device", updates.Rows[2].State); Assert.False(updates.Rows[2].CanUpdate);
        Assert.Equal(1, updates.Available); // The menu's badge.

        await server.UpdateCommand.ExecuteAsync(null); Assert.Empty(sent); // Greyed: nothing to update.
        await kitchen.UpdateCommand.ExecuteAsync(null); Assert.Empty(sent); Assert.Equal("Sure?", kitchen.UpdateLabel);
        await kitchen.UpdateCommand.ExecuteAsync(null);
        Assert.Equal(["POST /api/v1/rooms/c3/update"], sent);
        Assert.True(kitchen.Updating); Assert.False(kitchen.CanUpdate); Assert.Equal("Updating…", kitchen.State);
        Assert.Equal(0, updates.Available); Assert.False(updates.HasAvailable);
    }
}
