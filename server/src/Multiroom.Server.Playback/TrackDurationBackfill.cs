using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Multiroom.Server.Abstractions;
using Multiroom.Server.Library;

namespace Multiroom.Server.Playback;

// After playback is restored, update missing metadata through the normal queue and playlist stores.
public sealed partial class TrackDurationBackfill(QueueEngine queues, PlaylistStore playlists,
    TrackDurations durations, ILogger<TrackDurationBackfill> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var queued = queues.Queues.SelectMany(q => q.Items).Select(i => i.Track).OfType<Track>();
        var stored = playlists.TracksWithoutDuration();
        if (!stored.IsSuccess)
            LogPlaylistDurations(log, stored.Failure.Detail);
        var found = await durations.FindAsync(queued.Concat(stored.IsSuccess ? stored.Value : []), stoppingToken)
            .ConfigureAwait(false);
        if (found.Count == 0)
            return;
        await queues.FillDurationsAsync(found, stoppingToken).ConfigureAwait(false);
        stoppingToken.ThrowIfCancellationRequested();
        var filled = playlists.FillTrackDurations(found);
        if (!filled.IsSuccess)
            LogPlaylistDurations(log, filled.Failure.Detail);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not backfill playlist track durations: {Detail}")]
    private static partial void LogPlaylistDurations(ILogger log, string detail);
}
