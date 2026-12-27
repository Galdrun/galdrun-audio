using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Multiroom.Server.Abstractions;
using Multiroom.Server.Playback.Core;

namespace Multiroom.Server.Playback.Upnp;

// Directory keeps the list and each room's client files; ClientPath is the
// client's executable, which a release has beside the server's own.
public sealed record UpnpRoomsOptions(string Directory, string ClientPath);

// A UPnP renderer that is a room of this house. Client is the room's id.
public sealed record UpnpRoom(string Client, string Udn, string Name);

// Supported: this server can run such rooms, else Reason says why not.
public sealed record UpnpRoomsView(bool Supported, string? Reason, IReadOnlyList<UpnpRoom> Rooms);

// A renderer found by a search, and the room it already is.
public sealed record UpnpChoice(string Udn, string Name, string? Manufacturer, string? Model, string Address, string? Client);

// The UPnP rooms: which there are, and one client process for each
// (`upnpRenderer`, docs/agents/client.md). A process per room, as every other
// client: one that fails takes no other room with it. They end with this
// server, however it ends (--stop-with-stdin), and one that ends by itself is
// started again.
public sealed partial class UpnpRooms(UpnpRoomsOptions options, CoreLink link, ZoneKeeper zones, ILogger<UpnpRooms> log)
    : IHostedService, IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    private static readonly TimeSpan FirstPause = TimeSpan.FromSeconds(5), LastPause = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan StopWithin = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AttachEvery = TimeSpan.FromSeconds(2);
    // A speaker that misses a search or two stays found; the pages search every 30 s.
    private static readonly TimeSpan FoundFor = TimeSpan.FromSeconds(100);

    private sealed record Running(UpnpRoom Room, CancellationTokenSource Stop, Task Task);

    private readonly SemaphoreSlim _gate = new(1, 1); // adding and removing, one at a time
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Running> _rooms = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (UpnpSearch.Described Found, long At)> _found = new(StringComparer.OrdinalIgnoreCase);

    private string ListPath => Path.Combine(options.Directory, "rooms.json");
    private string DirectoryOf(string client) => Path.Combine(options.Directory, client);

    public UpnpRoomsView View()
    {
        lock (_lock)
        {
            return new UpnpRoomsView(Unsupported() is null, Unsupported(),
                [.. _rooms.Values.Select(r => r.Room).OrderBy(r => r.Client, StringComparer.Ordinal)]);
        }
    }

    public async Task<IReadOnlyList<UpnpChoice>> SearchAsync(CancellationToken ct)
    {
        var answered = await UpnpSearch.RenderersAsync(ct).ConfigureAwait(false);
        IReadOnlyList<UpnpRenderer> found;
        lock (_lock)
        {
            foreach (var renderer in answered)
                _found[renderer.Renderer.Udn] = (renderer, Stopwatch.GetTimestamp());
            foreach (var (udn, (_, at)) in _found.ToArray())
            {
                if (Stopwatch.GetElapsedTime(at) > FoundFor)
                    _found.Remove(udn);
            }
            found = UpnpSearch.Choices(_found.Values.Select(f => f.Found));
        }
        var rooms = View().Rooms;
        return [.. found.Select(r => new UpnpChoice(r.Udn, r.Name, r.Manufacturer, r.Model, r.Address,
            rooms.FirstOrDefault(room => string.Equals(room.Udn, r.Udn, StringComparison.OrdinalIgnoreCase))?.Client))];
    }

    public async Task<Result<UpnpRoom, CoreError>> AddAsync(string udn, string name, CancellationToken ct)
    {
        if (!UpnpSearch.IsUdn(udn))
            return Result.Fail(CoreError.InvalidArgument, $"udn \"{udn}\" must be a renderer's \"uuid:...\"");
        if (!House.IsRoomName(name))
            return Result.Fail(CoreError.InvalidArgument,
                $"name \"{name}\" must be 1 to 64 bytes without control characters or surrounding blanks");
        if (Unsupported() is { } reason)
            return Result.Fail(CoreError.Unavailable, reason);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (View().Rooms.FirstOrDefault(r => string.Equals(r.Udn, udn, StringComparison.OrdinalIgnoreCase)) is { } there)
                return Result.Fail(CoreError.Conflict, $"{udn} is the room {there.Client} already");
            var room = new UpnpRoom(RandomNumberGenerator.GetHexString(16, lowercase: true), udn, name);
            try
            {
                Directory.CreateDirectory(DirectoryOf(room.Client));
                // The client's own from here on: it completes the file and keeps the room's settings in it.
                File.WriteAllText(Path.Combine(DirectoryOf(room.Client), "client.json"),
                    JsonSerializer.Serialize(new { clientId = room.Client, name, upnpRenderer = udn, preferredSampleRate = 44100 }, Json));
                Save([.. View().Rooms, room]);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Result.Fail(CoreError.Failed, $"the room cannot be kept: {e.Message}");
            }
            Start(room);
            LogAdded(log, room.Client, udn);
            return room;
        }
        finally
        {
            _gate.Release();
        }
    }

    // Stops the room's client and forgets the room, connected or not.
    public async Task<Result<bool, CoreError>> RemoveAsync(string client, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Running? running;
            lock (_lock)
                running = _rooms.GetValueOrDefault(client);
            if (running is null)
                return Result.Fail(CoreError.NotFound, $"{client} is no UPnP room of this server");
            try
            {
                Save([.. View().Rooms.Where(r => r.Client != client)]);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Result.Fail(CoreError.Failed, $"the room cannot be removed: {e.Message}");
            }
            lock (_lock)
                _rooms.Remove(client);
            await StopAsync(running).ConfigureAwait(false);
            try
            {
                Directory.Delete(DirectoryOf(client), recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                LogFilesKept(log, client, e.Message);
            }
            LogRemoved(log, client);
        }
        finally
        {
            _gate.Release();
        }
        // The core notices a moment later that the client is gone.
        var until = Stopwatch.StartNew();
        while (true)
        {
            var forgot = await zones.ForgetAsync(client, ct).ConfigureAwait(false);
            if (forgot.IsSuccess || forgot.Failure.Code is CoreError.NotFound or CoreError.NotConnected)
                return true;
            if (forgot.Failure.Code != CoreError.Conflict || until.Elapsed > TimeSpan.FromSeconds(10))
                return forgot;
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        List<UpnpRoom> rooms = [];
        try
        {
            if (File.Exists(ListPath))
                rooms = JsonSerializer.Deserialize<List<UpnpRoom>>(File.ReadAllText(ListPath), Json) ?? [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            LogUnreadable(log, ListPath, e.Message);
        }
        if (rooms.Count > 0 && Unsupported() is { } reason)
            LogUnsupported(log, rooms.Count, reason);
        foreach (var room in rooms)
            Start(room);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Running[] rooms;
        lock (_lock)
            rooms = [.. _rooms.Values];
        await Task.WhenAll(rooms.Select(StopAsync)).ConfigureAwait(false);
    }

    public void Dispose() => _gate.Dispose();

    private string? Unsupported() => File.Exists(options.ClientPath) ? null
        : $"this server has no {Path.GetFileName(options.ClientPath)} beside it, which plays on UPnP speakers";

    private void Save(IReadOnlyList<UpnpRoom> rooms)
    {
        Directory.CreateDirectory(options.Directory);
        var temporary = ListPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(rooms, Json));
        File.Move(temporary, ListPath, overwrite: true);
    }

    private void Start(UpnpRoom room)
    {
        var stop = new CancellationTokenSource();
        lock (_lock)
            _rooms[room.Client] = new Running(room, stop, Task.Run(() => KeepRunningAsync(room, stop.Token), CancellationToken.None));
    }

    private static async Task StopAsync(Running running)
    {
        await running.Stop.CancelAsync().ConfigureAwait(false);
        await running.Task.ConfigureAwait(false);
    }

    private async Task KeepRunningAsync(UpnpRoom room, CancellationToken stop)
    {
        var pause = FirstPause;
        while (!stop.IsCancellationRequested && Unsupported() is null)
        {
            var ran = Stopwatch.StartNew();
            string ended;
            try
            {
                ended = await RunAsync(room, stop).ConfigureAwait(false);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException
                or SocketException or UnauthorizedAccessException)
            {
                ended = e.Message;
            }
            if (stop.IsCancellationRequested)
                return;
            if (ran.Elapsed > LastPause)
                pause = FirstPause;
            LogEnded(log, room.Client, ended, pause.TotalSeconds);
            try
            {
                await Task.Delay(pause, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            pause = pause * 2 < LastPause ? pause * 2 : LastPause;
        }
    }

    // One run of the room's client; says how it ended.
    private async Task<string> RunAsync(UpnpRoom room, CancellationToken stop)
    {
        var directory = DirectoryOf(room.Client);
        var start = new ProcessStartInfo(options.ClientPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            WorkingDirectory = directory,
        };
        foreach (var argument in new[]
        {
            "--stop-with-stdin", "--config", Path.Combine(directory, "client.json"),
            "--audio-cache", Path.Combine(directory, "audio_devices.json"), "--log-level", "warn",
            "--control-port", FreePort().ToString(CultureInfo.InvariantCulture),
        })
        {
            start.ArgumentList.Add(argument);
        }
        // What run.sh does for a Linux client on its own: the C++ runtime it was built with.
        var libraries = Path.Combine(Path.GetDirectoryName(options.ClientPath)!, "client-lib");
        if (Directory.Exists(libraries))
            start.Environment["LD_LIBRARY_PATH"] = libraries;
        using var process = new Process { StartInfo = start };
        process.ErrorDataReceived += (_, line) =>
        {
            if (!string.IsNullOrWhiteSpace(line.Data))
                LogClient(log, room.Client, line.Data);
        };
        process.Start();
        process.BeginErrorReadLine();
        LogStarted(log, room.Client, room.Udn, process.Id);
        using var attaching = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var attach = AttachAsync(room, attaching.Token);
        try
        {
            await process.WaitForExitAsync(stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.StandardInput.Close(); // its word to stop: it lets go of the speaker first
            using var patience = new CancellationTokenSource(StopWithin);
            try
            {
                await process.WaitForExitAsync(patience.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        await attaching.CancelAsync().ConfigureAwait(false);
        await attach.ConfigureAwait(false);
        return $"exit code {process.ExitCode}";
    }

    // Pointed at the core once per run, by the core itself, which knows the
    // address the client can reach it on: so a room also follows a changed one.
    private async Task AttachAsync(UpnpRoom room, CancellationToken stop)
    {
        try
        {
            while (true)
            {
                await Task.Delay(AttachEvery, stop).ConfigureAwait(false);
                var attached = await link.SendAsync(new ClientAttach(room.Client, null), stop).ConfigureAwait(false);
                if (attached.IsSuccess)
                    return;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // Free now; a client that finds it taken ends, and gets another.
    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Any, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "room {Client} added for the UPnP renderer {Udn}")]
    private static partial void LogAdded(ILogger log, string client, string udn);

    [LoggerMessage(Level = LogLevel.Information, Message = "UPnP room {Client} removed")]
    private static partial void LogRemoved(ILogger log, string client);

    [LoggerMessage(Level = LogLevel.Information, Message = "UPnP room {Client} ({Udn}): client started, process {Id}")]
    private static partial void LogStarted(ILogger log, string client, string udn, int id);

    [LoggerMessage(Level = LogLevel.Warning, Message = "UPnP room {Client}: its client ended ({How}); started again in {Seconds} s")]
    private static partial void LogEnded(ILogger log, string client, string how, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "UPnP room {Client}: {Line}")]
    private static partial void LogClient(ILogger log, string client, string line);

    [LoggerMessage(Level = LogLevel.Warning, Message = "UPnP room {Client} removed, but not its files: {Reason}")]
    private static partial void LogFilesKept(ILogger log, string client, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Path} cannot be read ({Reason}); no UPnP rooms")]
    private static partial void LogUnreadable(ILogger log, string path, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} UPnP rooms stay away: {Reason}")]
    private static partial void LogUnsupported(ILogger log, int count, string reason);
}
