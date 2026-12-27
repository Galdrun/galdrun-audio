using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Multiroom.Server.Playback.Upnp;
using Xunit;

namespace Multiroom.Server.Tests;

// UPnP rooms: the list, its files and what is refused. The client process is a stand-in that ends at once (the test
// host's own dotnet); a real one plays in client/tests/test_upnp_backend.cpp.
public sealed partial class ApiTests
{
    [Fact]
    public async Task Upnp_rooms_are_kept_and_removed_with_their_files()
    {
        var directory = Path.Combine(_dir.Path, "data", "upnp");
        await StartAsync(services: s => s.AddSingleton(new UpnpRoomsOptions(directory, Environment.ProcessPath!)));
        Assert.True((await Ok(HttpMethod.Get, "upnp/rooms"))["supported"]!.GetValue<bool>());
        var added = await Ok(HttpMethod.Post, "upnp/rooms", """{"udn":"uuid:b88b-4ef5","name":"Büro"}""");
        var client = added["client"]!.GetValue<string>();
        var config = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(directory, client, "client.json"), Ct))!;
        Assert.Equal((client, "Büro", "uuid:b88b-4ef5"), (config["clientId"]!.GetValue<string>(),
            config["name"]!.GetValue<string>(), config["upnpRenderer"]!.GetValue<string>()));
        Assert.Equal(client, Assert.Single((await Ok(HttpMethod.Get, "upnp/rooms"))["rooms"]!.AsArray())!["client"]!.GetValue<string>());
        Assert.Contains(client, await File.ReadAllTextAsync(Path.Combine(directory, "rooms.json"), Ct), StringComparison.Ordinal);

        await Refused(HttpMethod.Post, "upnp/rooms", """{"udn":"UUID:x","name":"Büro"}""", HttpStatusCode.BadRequest, "invalidArgument");
        await Refused(HttpMethod.Post, "upnp/rooms", """{"udn":"uuid:other","name":" "}""", HttpStatusCode.BadRequest, "invalidArgument");
        await Refused(HttpMethod.Post, "upnp/rooms", """{"udn":"uuid:B88B-4EF5","name":"Again"}""", HttpStatusCode.Conflict, "conflict");
        await Refused(HttpMethod.Delete, "upnp/rooms/roomA", null, HttpStatusCode.NotFound, "notFound");

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"upnp/rooms/{client}")).Status);
        Assert.Empty((await Ok(HttpMethod.Get, "upnp/rooms"))["rooms"]!.AsArray());
        Assert.False(Directory.Exists(Path.Combine(directory, client)));
    }

    [Fact]
    public async Task A_server_without_the_client_beside_it_says_so_and_adds_nothing()
    {
        await StartAsync();
        var view = await Ok(HttpMethod.Get, "upnp/rooms");
        Assert.False(view["supported"]!.GetValue<bool>());
        await Refused(HttpMethod.Post, "upnp/rooms", """{"udn":"uuid:b88b","name":"Büro"}""",
            HttpStatusCode.ServiceUnavailable, "unavailable", view["reason"]!.GetValue<string>());
    }
}
