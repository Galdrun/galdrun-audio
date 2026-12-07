using System.Collections.Concurrent;
using Multiroom.Server.Abstractions;
using Multiroom.Server.Providers;

namespace Multiroom.Server.Playback;

public sealed class TrackDurations(ProviderRegistry providers, TimeSpan timeout)
{
    internal async Task<IReadOnlyDictionary<(string ProviderId, string ProviderItemId), TimeSpan>> FindAsync(
        IEnumerable<Track> tracks, CancellationToken cancellationToken, bool limitBatch = false)
    {
        var found = new ConcurrentDictionary<(string, string), TimeSpan>();
        var missing = tracks.Where(t => t.Duration is null).Select(t => (t.ProviderId, t.ProviderItemId)).Distinct();
        using var batch = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // Adding a large list still waits at most one lookup timeout for metadata.
        if (limitBatch)
            batch.CancelAfter(timeout);
        try
        {
            await Parallel.ForEachAsync(missing,
                new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = batch.Token },
                async (key, ct) =>
                {
                    if (await FindOneAsync(key, ct).ConfigureAwait(false) is { } duration)
                        found.TryAdd(key, duration);
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && batch.IsCancellationRequested)
        {
        }
        return found;
    }

    private async Task<TimeSpan?> FindOneAsync((string ProviderId, string ProviderItemId) key, CancellationToken cancellationToken)
    {
        if (providers.Get<ITrackDurationProvider>(key.ProviderId) is not { IsSuccess: true } lookup)
            return null;
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(timeout);
        try
        {
            var result = await lookup.Value.GetTrackDurationAsync(key.ProviderItemId, bounded.Token)
                .WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            return result.IsSuccess && result.Value is { Ticks: > 0 } duration ? duration : null;
        }
#pragma warning disable CA1031 // An optional metadata lookup cannot prevent adding or playing a track.
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    internal static Track Fill(Track track, IReadOnlyDictionary<(string, string), TimeSpan> durations) =>
        track.Duration is null && durations.TryGetValue((track.ProviderId, track.ProviderItemId), out var duration)
            ? track with { Duration = duration } : track;
}
