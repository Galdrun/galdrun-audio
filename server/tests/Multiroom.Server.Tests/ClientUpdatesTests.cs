using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Multiroom.Server.Playback.Core;
using Multiroom.Server.Web.Updates;

namespace Multiroom.Server.Tests;

public sealed class ClientUpdatesTests : IAsyncDisposable
{
    private readonly FakeCore _core = new();
    private readonly FakeClient _client = new();
    private readonly Synchronised _events = new();
    private readonly CoreLink _link;
    private readonly string _directory = Directory.CreateTempSubdirectory("galdrun-client-updates").FullName;
    private readonly ClientUpdates _updates;

    public ClientUpdatesTests()
    {
        _link = new CoreLink(new CoreLinkOptions("127.0.0.1", _core.Port), [_events], NullLogger<CoreLink>.Instance);
        _core.Answer("discovery.clients", _ => new JsonObject
        {
            ["clients"] = new JsonArray(new JsonObject
            {
                ["client"] = "kitchen",
                ["address"] = "127.0.0.1",
                ["controlPort"] = _client.Port,
                ["protocolVersion"] = 2,
                ["present"] = true,
                ["lastSeenMsAgo"] = 500,
                ["firstSeenMsAgo"] = 9000,
                ["beacons"] = 5,
                ["connected"] = true,
            }, new JsonObject // switched off: not asked, not updated
            {
                ["client"] = "attic",
                ["address"] = "127.0.0.1",
                ["controlPort"] = _client.Port,
                ["protocolVersion"] = 2,
                ["active"] = false,
                ["present"] = true,
                ["lastSeenMsAgo"] = 500,
                ["firstSeenMsAgo"] = 9000,
                ["beacons"] = 5,
                ["connected"] = false,
            }),
            ["forgotten"] = 0,
        });
        // No release on "GitHub": only the package dropped into the directory.
        _updates = new ClientUpdates(new ClientUpdatesOptions(_directory,
            new Uri($"http://127.0.0.1:{_client.Port}/releases")), _link, NullLogger<ClientUpdates>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        _updates.Dispose();
        await _link.StopAsync(CancellationToken.None);
        _link.Dispose();
        await _core.DisposeAsync();
        _client.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private async Task<byte[]> StartWithPackageAsync(string name)
    {
        await _link.StartAsync(Ct);
        await _events.Done.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var bytes = Encoding.UTF8.GetBytes("not really a tarball");
        await File.WriteAllBytesAsync(Path.Combine(_directory, name), bytes, Ct);
        return bytes;
    }

    [Fact]
    public async Task A_newer_package_is_offered_and_uploaded_with_its_hash()
    {
        var bytes = await StartWithPackageAsync("galdrun-client-v0.2.0-linux-armv7.tar.gz");

        var view = await _updates.GetAsync("kitchen", Ct);
        Assert.True(view.IsSuccess, view.ToString());
        Assert.Equal(("0.1.0", "linux-armv7", "v0.2.0", true), (view.Value.Version, view.Value.Target,
            view.Value.Latest, view.Value.Available));

        var listed = await _updates.ListAsync(Ct);
        Assert.True(listed.IsSuccess, listed.ToString());
        Assert.Equal(("kitchen", true), (Assert.Single(listed.Value).Client, listed.Value[0].Available));

        var updated = await _updates.UpdateAsync("kitchen", Ct);
        Assert.True(updated.IsSuccess, updated.ToString());
        Assert.True(updated.Value.Updating);
        var upload = Assert.Single(_client.Uploads);
        Assert.Equal(bytes, upload.Body);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), upload.Sha256);
    }

    // POST /api/v1/updates/check: the releases are listed again at the next read, but not again within
    // CheckAgainAfter of the last listing (GitHub's hourly limit).
    [Fact]
    public async Task A_check_lists_the_releases_again_at_most_once_a_minute()
    {
        await StartWithPackageAsync("galdrun-client-v0.2.0-linux-armv7.tar.gz");
        await _updates.ListAsync(Ct);
        var listed = _client.ReleaseLists;
        Assert.True(listed > 0);
        await _updates.ListAsync(Ct);
        Assert.Equal(listed, _client.ReleaseLists); // Kept for an hour.
        _updates.CheckAgain();
        await _updates.ListAsync(Ct);
        Assert.Equal(listed, _client.ReleaseLists); // Listed just now.
        _updates.CheckAgainAfter = TimeSpan.Zero;
        _updates.CheckAgain();
        await _updates.ListAsync(Ct);
        Assert.True(_client.ReleaseLists > listed);
    }

    [Fact]
    public async Task A_client_that_names_an_image_gets_only_that_file_of_the_zip()
    {
        await _link.StartAsync(Ct);
        await _events.Done.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        _client.Target = "esp32-a1s";
        _client.Image = "galdrun-client.bin";
        var image = Encoding.UTF8.GetBytes("not really an app image");
        using (var zip = ZipFile.Open(Path.Combine(_directory, "galdrun-client-v0.2.0-esp32-a1s.zip"), ZipArchiveMode.Create))
        {
            foreach (var (name, bytes) in new[]
                     {
                         ("galdrun-client-v0.2.0-esp32-a1s/bootloader/bootloader.bin", "boot"u8.ToArray()),
                         ("galdrun-client-v0.2.0-esp32-a1s/galdrun-client.bin", image),
                     })
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(bytes);
            }
        }

        var updated = await _updates.UpdateAsync("kitchen", Ct);
        Assert.True(updated.IsSuccess, updated.ToString());
        var upload = Assert.Single(_client.Uploads);
        Assert.Equal(image, upload.Body);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(image)), upload.Sha256);
    }

    [Fact]
    public async Task Nothing_newer_or_an_unsupported_client_is_refused_without_an_upload()
    {
        await StartWithPackageAsync("galdrun-client-v0.1.0-linux-armv7.tar.gz");
        var same = await _updates.UpdateAsync("kitchen", Ct);
        Assert.Equal(UpdateError.Conflict, same.Failure.Code);

        _client.Supported = false;
        var unsupported = await _updates.UpdateAsync("kitchen", Ct);
        Assert.Equal(UpdateError.Unavailable, unsupported.Failure.Code);
        Assert.Contains("RAM", unsupported.Failure.Detail, StringComparison.Ordinal);

        Assert.Equal(UpdateError.NotFound, (await _updates.GetAsync("attic", Ct)).Failure.Code);
        Assert.Empty(_client.Uploads);
    }

    [Fact]
    public async Task A_newer_kernel_bundle_is_offered_and_uploaded_to_the_kernel_updater()
    {
        var bytes = await StartWithPackageAsync("galdrun-kernel-v6.12.112.1-raumfeld-connector2.tar.gz");
        _client.Kernel = new JsonObject
        {
            ["target"] = "raumfeld-connector2", ["version"] = "6.12.112", ["supported"] = true, ["trial"] = false,
        };

        var view = await _updates.GetAsync("kitchen", Ct);
        Assert.True(view.IsSuccess, view.ToString());
        Assert.False(view.Value.Available); // no client package
        var kernel = Assert.IsType<KernelUpdateView>(view.Value.Kernel);
        Assert.Equal(("6.12.112", "v6.12.112.1", true), (kernel.Version, kernel.Latest, kernel.Available));

        var updated = await _updates.UpdateKernelAsync("kitchen", Ct);
        Assert.True(updated.IsSuccess, updated.ToString());
        var upload = Assert.Single(_client.Uploads);
        Assert.Equal("/api/kernel-update", upload.Path);
        Assert.Equal(bytes, upload.Body);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), upload.Sha256);

        // The same revision already runs; a kernel on trial takes no other.
        _client.Kernel["version"] = "6.12.112.1";
        Assert.Equal(UpdateError.Conflict, (await _updates.UpdateKernelAsync("kitchen", Ct)).Failure.Code);
        _client.Kernel["version"] = "6.12.112";
        _client.Kernel["trial"] = true;
        Assert.Equal(UpdateError.Conflict, (await _updates.UpdateKernelAsync("kitchen", Ct)).Failure.Code);
        Assert.False(Assert.IsType<KernelUpdateView>((await _updates.GetAsync("kitchen", Ct)).Value.Kernel).Available);
        _client.Kernel = null;
        Assert.Equal(UpdateError.Unavailable, (await _updates.UpdateKernelAsync("kitchen", Ct)).Failure.Code);
        Assert.Single(_client.Uploads);
    }

    // The app that asked can be gone while the update goes on: it is shown as updating, not started twice, and what
    // the client said meanwhile is not kept for long.
    [Fact]
    public async Task A_running_update_is_shown_and_refuses_a_second_one()
    {
        await StartWithPackageAsync("galdrun-client-v0.2.0-linux-armv7.tar.gz");
        _client.UploadHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = _updates.UpdateAsync("kitchen", Ct);
        await _client.UploadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(UpdateError.Conflict, (await _updates.UpdateAsync("kitchen", Ct)).Failure.Code);
        Assert.Equal(UpdateError.Conflict, (await _updates.UpdateKernelAsync("kitchen", Ct)).Failure.Code);
        Assert.True(Assert.Single((await _updates.ListAsync(Ct)).Value).Updating);

        _client.UploadHeld.SetResult();
        Assert.True((await first).IsSuccess);
        Assert.Single(_client.Uploads);
        Assert.False(Assert.Single((await _updates.ListAsync(Ct)).Value).Updating);
    }

    [Fact]
    public async Task A_client_that_was_updating_is_asked_again_soon()
    {
        await StartWithPackageAsync("galdrun-client-v0.2.0-linux-armv7.tar.gz");
        _client.Updating = true;
        Assert.True(Assert.Single((await _updates.ListAsync(Ct)).Value).Updating);
        _client.Updating = false;
        Assert.True(Assert.Single((await _updates.ListAsync(Ct)).Value).Updating); // Kept, but not for ten minutes.
        await Task.Delay(TimeSpan.FromSeconds(10.5), Ct);
        Assert.False(Assert.Single((await _updates.ListAsync(Ct)).Value).Updating);
    }

    [Fact]
    public async Task A_download_replaces_the_older_ones_for_its_target_only()
    {
        await StartWithPackageAsync("galdrun-client-v0.0.9-linux-armv7.tar.gz"); // dropped in by hand
        string Kept(string tag, string name)
        {
            var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_directory, tag)).FullName, name);
            File.WriteAllText(path, "old");
            return path;
        }
        var old = Kept("v0.0.8", "galdrun-client-v0.0.8-linux-armv7.tar.gz");
        var partial = Kept("v0.0.7", "galdrun-client-v0.0.7-linux-armv7.tar.gz.part");
        var other = Kept("v0.0.7", "galdrun-client-v0.0.7-linux-x64.tar.gz");
        var kernel = Kept("v6.12.112.1", "galdrun-kernel-v6.12.112.1-raumfeld-connector2.tar.gz");
        _client.Releases = $$"""
            [{"assets":[{"name":"galdrun-client-v0.2.0-linux-armv7.tar.gz",
              "browser_download_url":"http://127.0.0.1:{{_client.Port}}/asset"}]}]
            """;

        var updated = await _updates.UpdateAsync("kitchen", Ct);
        Assert.True(updated.IsSuccess, updated.ToString());
        Assert.Equal("asset"u8.ToArray(), Assert.Single(_client.Uploads).Body);
        Assert.True(File.Exists(Path.Combine(_directory, "v0.2.0", "galdrun-client-v0.2.0-linux-armv7.tar.gz")));
        Assert.False(Directory.Exists(Path.GetDirectoryName(old)));
        Assert.False(File.Exists(partial));
        Assert.True(File.Exists(other));
        Assert.True(File.Exists(kernel));
        Assert.True(File.Exists(Path.Combine(_directory, "galdrun-client-v0.0.9-linux-armv7.tar.gz")));
    }

    private sealed class Synchronised : ICoreEventSubscriber
    {
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask HandleAsync(CoreEvent coreEvent, CancellationToken cancellationToken)
        {
            if (coreEvent is CoreSynchronised)
                Done.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }

    // The client's control port: POST /api answers getUpdate, POST
    // /api/update records the upload, GET /releases is an empty release list.
    private sealed class FakeClient : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();

        public sealed record Upload(byte[] Body, string? Sha256, string Path);

        public List<Upload> Uploads { get; } = [];

        public bool Supported { get; set; } = true;

        public bool Updating { get; set; }

        public string Releases { get; set; } = "[]";

        // An upload is answered only once UploadHeld (when set) is.
        public TaskCompletionSource? UploadHeld { get; set; }

        public TaskCompletionSource UploadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Target { get; set; } = "linux-armv7";

        public string? Image { get; set; }

        // What getUpdate says about the firmware's kernel; null: no kernel updater.
        public JsonObject? Kernel { get; set; }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        // How often GET /releases (the release list, "GitHub") was asked.
        private int _releaseLists;
        public int ReleaseLists => Volatile.Read(ref _releaseLists);
        private string Released() { Interlocked.Increment(ref _releaseLists); return Releases; }

        public FakeClient()
        {
            _listener.Start();
            _ = Task.Run(ServeAsync);
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            _stop.Dispose();
        }

        private async Task ServeAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient connection;
                try
                {
                    connection = await _listener.AcceptTcpClientAsync(_stop.Token);
                }
                catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    return;
                }
                _ = ServeAsync(connection);
            }
        }

        private async Task ServeAsync(TcpClient connection)
        {
            using (connection)
                await AnswerAsync(connection.GetStream());
        }

        private async Task AnswerAsync(NetworkStream stream)
        {
            var buffer = new List<byte>();
            var chunk = new byte[8192];
            int headerEnd;
            while ((headerEnd = IndexOf(buffer, "\r\n\r\n"u8.ToArray())) < 0)
            {
                var read = await stream.ReadAsync(chunk);
                if (read == 0)
                    return;
                buffer.AddRange(chunk.AsSpan(0, read));
            }
            var head = Encoding.ASCII.GetString([.. buffer.Take(headerEnd)]).Split("\r\n");
            string? Header(string name) => head.Skip(1)
                .Select(l => l.Split(':', 2))
                .FirstOrDefault(p => p.Length == 2 && p[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))?[1].Trim();
            var length = int.Parse(Header("Content-Length") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
            while (buffer.Count < headerEnd + 4 + length)
            {
                var read = await stream.ReadAsync(chunk);
                if (read == 0)
                    return;
                buffer.AddRange(chunk.AsSpan(0, read));
            }
            var body = buffer.Skip(headerEnd + 4).Take(length).ToArray();
            var target = head[0].Split(' ')[1];
            if (target is "/api/update" or "/api/kernel-update")
            {
                UploadStarted.TrySetResult();
                if (UploadHeld is { } held)
                    await held.Task;
            }

            var answer = target switch
            {
                "/releases" => Released(),
                "/asset" => "asset",
                "/api/update" or "/api/kernel-update" => Record(body, Header("X-Galdrun-Sha256"), target),
                _ => new JsonObject
                {
                    ["ok"] = true,
                    ["command"] = "getUpdate",
                    ["version"] = "0.1.0",
                    ["target"] = Target,
                    ["image"] = Image,
                    ["supported"] = Supported,
                    ["reason"] = Supported ? null : "the client runs from RAM",
                    ["trial"] = false,
                    ["updating"] = Updating,
                    ["kernel"] = Kernel?.DeepClone(),
                }.ToJsonString(),
            };
            var bytes = Encoding.UTF8.GetBytes(answer);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"));
            await stream.WriteAsync(bytes);
        }

        private string Record(byte[] body, string? sha256, string path)
        {
            Uploads.Add(new Upload(body, sha256, path));
            return """{"ok":true,"command":"update","updating":true}""";
        }

        private static int IndexOf(List<byte> data, byte[] pattern)
        {
            for (var i = 0; i + pattern.Length <= data.Count; i++)
            {
                var match = true;
                for (var j = 0; j < pattern.Length && match; j++)
                    match = data[i + j] == pattern[j];
                if (match)
                    return i;
            }
            return -1;
        }
    }
}
