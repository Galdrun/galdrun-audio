using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Multiroom.Server.Playback.Core;
using Multiroom.Server.Playback.Upnp;

namespace Multiroom.Server.Web.Api;

public sealed partial class ApiEndpoint
{
    private sealed record UpnpRoomRequest(string Udn, string Name);

    // UPnP speakers as rooms. A search takes about three seconds.
    private void MapUpnp(WebApplication app)
    {
        app.MapGet("/api/v1/upnp/renderers", (Delegate)(async (HttpContext c) =>
            Json(await upnpRooms.SearchAsync(c.RequestAborted).ConfigureAwait(false))));
        app.MapGet("/api/v1/upnp/rooms", () => Json(upnpRooms.View()));
        app.MapPost("/api/v1/upnp/rooms", (Delegate)((HttpContext c) =>
            WithBody<UpnpRoomRequest, UpnpRoom, CoreError>(c,
                b => upnpRooms.AddAsync(b.Udn, b.Name, c.RequestAborted), StatusCodes.Status201Created)));
        // Connected or not: its client is this server's to stop.
        app.MapDelete("/api/v1/upnp/rooms/{client}", async (string client, HttpContext c) =>
        {
            var removed = await upnpRooms.RemoveAsync(client, c.RequestAborted).ConfigureAwait(false);
            return removed.IsSuccess ? RoomForgotten(client) : Error(removed.Failure);
        });
    }
}
