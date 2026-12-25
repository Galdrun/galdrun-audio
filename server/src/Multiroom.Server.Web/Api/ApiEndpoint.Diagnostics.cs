using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Multiroom.Server.Abstractions;
using Multiroom.Server.Playback.Core;

namespace Multiroom.Server.Web.Api;

public sealed partial class ApiEndpoint
{
    // GET diagnostics answers a zip for a bug report (DiagnosticsExport): the
    // logs, the config without its secrets, and what the server, the core and
    // every client say about themselves now. It is answered whatever is
    // broken; manifest.json says what is missing and why.
    private void MapDiagnostics(WebApplication app) =>
        app.MapGet("/api/v1/diagnostics", (Delegate)ExportDiagnosticsAsync);

    private async Task<IResult> ExportDiagnosticsAsync(HttpContext context)
    {
        var ct = context.RequestAborted;
        if (UnknownQuery(context.Request) is { } unknown)
            return Error(unknown);

        var live = new Dictionary<string, byte[]>();
        var problems = new List<string>();
        async Task View(string path, Func<Task<object>> read)
        {
            try
            {
                live[path] = DiagnosticsExport.Serialize(await read().ConfigureAwait(false));
            }
#pragma warning disable CA1031 // A view that fails is what the export is made to show, not its end.
            catch (Exception e) when (!ct.IsCancellationRequested)
#pragma warning restore CA1031
            {
                problems.Add($"{path}: {e}");
            }
        }
        async Task Core<TReply>(string path, CoreCommand<TReply> command)
            where TReply : notnull
        {
            var reply = await link.SendAsync(command, ct).ConfigureAwait(false);
            if (reply.IsSuccess)
                await View(path, () => Task.FromResult<object>(reply.Value)).ConfigureAwait(false);
            else
                problems.Add($"{path}: {reply.Failure}");
        }

        await View("server/status.json", () => StatusViewAsync(ct)).ConfigureAwait(false);
        await View("server/system.json", async () => await system.LatestAsync(ct).ConfigureAwait(false)).ConfigureAwait(false);
        await View("server/rooms.json", async () => await house.RoomsAsync(ct).ConfigureAwait(false)).ConfigureAwait(false);
        await View("server/zones.json", () => Task.FromResult<object>(house.Zones())).ConfigureAwait(false);
        await View("server/queues.json", () => Task.FromResult<object>(house.ZoneNames().Select(zone =>
        {
            var queue = queues.GetQueue(zone);
            return new { zone, queue = queue.IsSuccess ? queue.Value : null };
        }).ToList())).ConfigureAwait(false);
        await View("server/settings.json", () => Task.FromResult<object>(new
        {
            logging = logSettings.View,
            playback = player.Settings.Current,
            folders = indexer.Folders,
        })).ConfigureAwait(false);
        await View("server/events.json", () => Task.FromResult<object>(events.Recent())).ConfigureAwait(false);
        await View("core/cores.json", () => Task.FromResult<object>(CoresOf())).ConfigureAwait(false);
        await Core("core/status.json", new GetStatus()).ConfigureAwait(false);
        await Core("core/audio.json", new GetAudioSettings()).ConfigureAwait(false);

        var heard = await link.SendAsync(new GetDiscoveredClients(), ct).ConfigureAwait(false);
        if (!heard.IsSuccess)
            problems.Add($"clients: {heard.Failure}");
        var zip = await diagnostics.CreateAsync(live, heard.IsSuccess ? heard.Value.Clients : [], problems, ct)
            .ConfigureAwait(false);
        var name = string.Create(CultureInfo.InvariantCulture, $"galdrun-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.zip");
        return Results.File(zip, "application/zip", name);
    }
}
