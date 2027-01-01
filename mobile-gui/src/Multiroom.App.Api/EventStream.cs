using System.Net;
using System.Runtime.CompilerServices;
using System.Text;

namespace Multiroom.App.Api;

public sealed record ServerEvent(string? Id, string Type, string Data);

public sealed class EventStream(MultiroomClient client)
{
    public string? LastEventId { get; private set; }
    // The server writes a line (a ping) at least every 15 s: this long without one, the connection is dead (the server
    // lost power, the phone changed its network) though nothing closed it, and it is made anew.
    public TimeSpan Silence { get; init; } = TimeSpan.FromSeconds(45);

    public async Task RunAsync(Func<ServerEvent, Task> received, Func<bool, Task> connection,
        CancellationToken ct, TimeSpan? retryDelay = null)
    {
        var attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var request = client.Request(HttpMethod.Get, "events");
                request.Headers.Accept.ParseAdd("text/event-stream");
                if (!string.IsNullOrEmpty(LastEventId)) request.Headers.TryAddWithoutValidation("Last-Event-ID", LastEventId);
                using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                headerTimeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var response = await client.OpenAsync(request, headerTimeout.Token).ConfigureAwait(false);
                if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
                    throw new IOException("Unexpected event stream content type.");
                await connection(true).ConfigureAwait(false); // Every reconnect re-reads REST, even with successful replay.
                using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
                quiet.CancelAfter(Silence);
                await foreach (var entry in ParseAsync(stream, quiet.Token, () => quiet.CancelAfter(Silence)).ConfigureAwait(false))
                {
                    await received(entry).ConfigureAwait(false);
                    if (entry.Id is not null) LastEventId = entry.Id;
                    attempt = 0;
                }
            }
            // Any failure, not only the network's: Android's stream throws Java's IllegalStateException when it is closed
            // while a read still waits. Let through, it ended the stream for good and left the app without its session.
            catch (Exception) when (ct.IsCancellationRequested) { break; }
            catch (Exception) { }
            await connection(false).ConfigureAwait(false);
            await Task.Delay(retryDelay ?? TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, Math.Min(attempt++, 5)))), ct).ConfigureAwait(false);
        }
    }

    public static async IAsyncEnumerable<ServerEvent> ParseAsync(Stream stream,
        [EnumeratorCancellation] CancellationToken ct = default, Action? lineRead = null)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, true, 4096, leaveOpen: true);
        string? id = null;
        var type = "message";
        var data = new StringBuilder();
        // Not every platform's stream ends a read when it is cancelled; the wait for it does.
        while (await reader.ReadLineAsync(ct).AsTask().WaitAsync(ct).ConfigureAwait(false) is { } line)
        {
            lineRead?.Invoke();
            if (line.Length > 1024 * 1024 || data.Length + line.Length > 4 * 1024 * 1024)
                throw new IOException("Event exceeds the controller's bounded event size.");
            if (line.Length == 0)
            {
                if (data.Length > 0) yield return new ServerEvent(id, type, data.ToString(0, data.Length - 1));
                id = null;
                type = "message";
                data.Clear();
                continue;
            }
            if (line[0] == ':') continue;
            var colon = line.IndexOf(':');
            var field = colon < 0 ? line : line[..colon];
            var value = colon < 0 ? "" : line[(colon + 1)..];
            if (value.StartsWith(' ')) value = value[1..];
            switch (field)
            {
                case "id" when !value.Contains('\0'): id = value; break;
                case "event": type = value; break;
                case "data": data.Append(value).Append('\n'); break;
            }
        }
        // An incomplete frame at EOF is discarded; it will be replayed on reconnect.
    }
}
