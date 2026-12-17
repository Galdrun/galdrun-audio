using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Multiroom.Server.Abstractions;
using Multiroom.Server.Playback;
using Multiroom.Server.Playback.Core;

namespace Multiroom.Server.Web.Api;

// A room's settings as a backup keeps them: those this server keeps for it
// (user, Audio Control, latency, equalizer, maximum volume, inputs on) and
// those its client keeps (device, buffer, volume control, drift correction,
// button bindings, LEDs, Bluetooth quality, idle delays). Absent where the
// room did not say, and then left as it is on import.
public sealed record BackupRoom(
    string Client,
    string Name,
    string? User = null,
    AudioControl? AudioControl = null,
    ulong? OutputLatencyMs = null,
    CoreEqualizer? Equalizer = null,
    double? MaxVolumeDb = null,
    bool? InputsEnabled = null,
    string? AudioDeviceId = null,
    uint? BufferMs = null,
    VolumeControl? VolumeControl = null,
    bool? Normalization = null,
    DriftCorrection? DriftCorrection = null,
    IReadOnlyList<BackupInput>? Inputs = null,
    bool? LedsOff = null,
    string? BluetoothQuality = null,
    uint? StandbyAfterSeconds = null,
    uint? DeepSleepAfterSeconds = null);

public sealed record BackupInput(string Id, IReadOnlyDictionary<string, CoreInputBinding> Bindings);

// Restart: "now" when the server restarts into the staged server parts,
// "manual" when it cannot restart itself, absent when none was staged.
public sealed record BackupImported(
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Staged,
    string? Restart,
    bool CoreRestartPending,
    IReadOnlyList<string> Warnings);

public sealed partial class ApiEndpoint
{
    // GET backup?parts=a,b answers the zip; GET backup/parts what it can
    // hold. POST backup/inspect and backup/import take the zip as
    // multipart/form-data, field `file`; import also `parts` (comma
    // separated) and `rooms`, a JSON object from the backup's room to the
    // room that takes its settings ("" for none). Without `rooms` each
    // backup room goes to the room of the same id, where there is one.
    private void MapBackup(WebApplication app)
    {
        app.MapGet("/api/v1/backup/parts", () => Json(new
        {
            parts = Backups.Parts,
            canRestart = backups.CanRestart,
            importPending = backups.ImportPending,
        }));
        app.MapGet("/api/v1/backup", (Delegate)ExportBackupAsync);
        app.MapPost("/api/v1/backup/inspect", (Delegate)InspectBackupAsync);
        app.MapPost("/api/v1/backup/import", (Delegate)ImportBackupAsync);
    }

    private async Task<IResult> ExportBackupAsync(HttpContext context)
    {
        var ct = context.RequestAborted;
        if (UnknownQuery(context.Request, "parts") is { } unknown)
            return Error(unknown);
        var parts = Backups.PartsOf(context.Request.Query["parts"].ToString().Split(','));
        if (!parts.IsSuccess)
            return Error(parts.Failure);

        var live = new Dictionary<string, object>();
        if (parts.Value.Contains(Backups.CorePart))
        {
            var audio = await link.SendAsync(new GetAudioSettings(), ct).ConfigureAwait(false);
            if (!audio.IsSuccess)
                return Error(audio.Failure);
            live[Backups.CoreEntry] = audio.Value.Audio;
        }
        if (parts.Value.Contains(Backups.RoomsPart))
        {
            var rooms = await house.RoomsAsync(ct).ConfigureAwait(false);
            live[Backups.RoomsEntry] = await Task.WhenAll(rooms.Select(r => BackupRoomOf(r, ct))).ConfigureAwait(false);
        }
        var zip = backups.Export(parts.Value, live);
        if (!zip.IsSuccess)
            return Error(zip.Failure);
        var name = string.Create(CultureInfo.InvariantCulture, $"galdrun-backup-{DateTime.Now:yyyyMMdd-HHmm}.zip");
        return Results.File(zip.Value, "application/zip", name);
    }

    private async Task<IResult> InspectBackupAsync(HttpContext context)
    {
        var form = await ReadBackupFormAsync(context).ConfigureAwait(false);
        if (!form.IsSuccess)
            return Error(form.Failure);
        var upload = form.Value.File.OpenReadStream();
        await using (upload.ConfigureAwait(false))
        {
            var opened = OpenZip(upload);
            if (!opened.IsSuccess)
                return Error(opened.Failure);
            using var zip = opened.Value.Zip;
            var manifest = opened.Value.Manifest;
            IReadOnlyList<BackupRoom> saved = [];
            if (manifest.Parts.Contains(Backups.RoomsPart))
            {
                var read = SavedRooms(zip);
                if (!read.IsSuccess)
                    return Error(read.Failure);
                saved = read.Value;
            }
            var rooms = await house.RoomsAsync(context.RequestAborted).ConfigureAwait(false);
            return Json(new
            {
                manifest.Created,
                manifest.ServerVersion,
                manifest.SchemaVersion,
                manifest.Parts,
                rooms = saved.Select(r => new { r.Client, r.Name }),
                targets = rooms.Select(r => new { r.Client, r.Name, connected = r.Actual?.Connected == true }),
                canRestart = backups.CanRestart,
                importPending = backups.ImportPending,
            });
        }
    }

    private async Task<IResult> ImportBackupAsync(HttpContext context)
    {
        var ct = context.RequestAborted;
        var form = await ReadBackupFormAsync(context).ConfigureAwait(false);
        if (!form.IsSuccess)
            return Error(form.Failure);
        var parts = Backups.PartsOf(form.Value.Form["parts"].ToString().Split(','));
        if (!parts.IsSuccess)
            return Error(parts.Failure);
        Dictionary<string, string>? mapping = null;
        if (form.Value.Form["rooms"].ToString() is { Length: > 0 } roomsText)
        {
            try
            {
                mapping = JsonSerializer.Deserialize<Dictionary<string, string>>(roomsText);
            }
            catch (JsonException e)
            {
                return Error(Result.Fail(ApiRequestError.InvalidRequest, $"rooms: {e.Message}"));
            }
        }
        var server = parts.Value.Where(Backups.IsServerPart).ToList();
        if (server.Count > 0 && backups.ImportPending)
            return Error(Result.Fail(BackupError.Conflict, "an import is already waiting for the server's restart"));

        var upload = form.Value.File.OpenReadStream();
        await using (upload.ConfigureAwait(false))
        {
            var applied = new List<string>();
            var warnings = new List<string>();
            var coreRestartPending = false;
            var opened = OpenZip(upload);
            if (!opened.IsSuccess)
                return Error(opened.Failure);
            using (var zip = opened.Value.Zip)
            {
                if (parts.Value.FirstOrDefault(p => !opened.Value.Manifest.Parts.Contains(p)) is { } missing)
                    return Error(Result.Fail(BackupError.InvalidArgument, $"the backup holds no part {missing}"));

                if (parts.Value.Contains(Backups.RoomsPart))
                {
                    var saved = SavedRooms(zip);
                    if (!saved.IsSuccess)
                        return Error(saved.Failure);
                    var rooms = await house.RoomsAsync(ct).ConfigureAwait(false);
                    var targets = RoomTargets(saved.Value, rooms, mapping);
                    if (!targets.IsSuccess)
                        return Error(targets.Failure);
                    foreach (var (room, target) in targets.Value)
                        await RestoreRoomAsync(room, target, warnings, ct).ConfigureAwait(false);
                    applied.Add(Backups.RoomsPart);
                }
                if (parts.Value.Contains(Backups.CorePart))
                {
                    if (Backups.ReadLive<CoreAudioSettings>(zip, Backups.CoreEntry) is { } audio)
                        coreRestartPending = await RestoreCoreAsync(audio, warnings, ct).ConfigureAwait(false);
                    else
                        warnings.Add("core: the backup holds no core settings");
                    applied.Add(Backups.CorePart);
                }
            }

            string? restart = null;
            if (server.Count > 0)
            {
                var staged = backups.Stage(upload, server);
                if (!staged.IsSuccess)
                    return Error(staged.Failure);
                restart = staged.Value ? "now" : "manual";
            }
            return Json(new BackupImported(applied, server, restart, coreRestartPending, warnings));
        }
    }

    // --- rooms ----------------------------------------------------------------

    private async Task<BackupRoom> BackupRoomOf(RoomView room, CancellationToken ct)
    {
        var actual = room.Actual;
        ClientLedSettings? leds = null;
        ClientBluetoothSettings? bluetooth = null;
        ClientPowerSettings? power = null;
        // Reached through the client itself: not for a room that is away.
        if (actual?.Connected == true)
        {
            var ledsTask = link.SendAsync(new ClientGetLeds(room.Client), ct);
            var bluetoothTask = actual.Capabilities?.BluetoothOutput == true
                ? link.SendAsync(new ClientGetBluetooth(room.Client), ct)
                : null;
            var powerTask = link.SendAsync(new ClientGetPower(room.Client), ct);
            leds = (await ledsTask.ConfigureAwait(false)) is { IsSuccess: true } l && l.Value.Supported ? l.Value : null;
            if (bluetoothTask is not null && await bluetoothTask.ConfigureAwait(false) is { IsSuccess: true } b)
                bluetooth = b.Value;
            power = (await powerTask.ConfigureAwait(false)) is { IsSuccess: true } p && p.Value.Supported ? p.Value : null;
        }
        var desired = room.Desired;
        return new BackupRoom(room.Client, room.Name, room.User, desired.AudioControl, desired.OutputLatencyMs,
            desired.Equalizer, desired.MaxVolumeDb, desired.InputsEnabled,
            string.IsNullOrEmpty(actual?.AudioDevices?.Configured) ? null : actual.AudioDevices.Configured,
            actual?.BufferMs, actual?.VolumeControl?.Configured, actual?.VolumeControl?.Normalization,
            actual?.DriftCorrection?.Mode,
            actual?.Inputs is { Count: > 0 } inputs ? [.. inputs.Select(i => new BackupInput(i.Id, i.Bindings))] : null,
            leds?.Off, bluetooth?.Quality, power?.StandbyAfterSeconds, power?.DeepSleepAfterSeconds);
    }

    private static Result<IReadOnlyList<BackupRoom>, BackupError> SavedRooms(ZipArchive zip)
    {
        try
        {
            return Backups.ReadLive<List<BackupRoom>>(zip, Backups.RoomsEntry) ?? [];
        }
        catch (Exception e) when (e is JsonException or InvalidDataException)
        {
            return Result.Fail(BackupError.InvalidArgument, $"{Backups.RoomsEntry}: {e.Message}");
        }
    }

    // Each backup room and the room it goes to: the mapping's, else the room
    // of the same id. A room no mapping and no id leads to is left out.
    private static Result<List<(BackupRoom Room, RoomView Target)>, BackupError> RoomTargets(
        IReadOnlyList<BackupRoom> saved, IReadOnlyList<RoomView> rooms, Dictionary<string, string>? mapping)
    {
        var known = rooms.ToDictionary(r => r.Client, StringComparer.Ordinal);
        if (mapping?.Keys.FirstOrDefault(k => saved.All(r => r.Client != k)) is { } stray)
            return Result.Fail(BackupError.InvalidArgument, $"rooms: the backup holds no room {stray}");
        var targets = new List<(BackupRoom, RoomView)>();
        foreach (var room in saved)
        {
            var target = mapping is null ? (known.ContainsKey(room.Client) ? room.Client : null)
                : mapping.GetValueOrDefault(room.Client);
            if (string.IsNullOrEmpty(target))
                continue;
            if (!known.TryGetValue(target, out var view))
                return Result.Fail(BackupError.InvalidArgument, $"rooms: there is no room {target}");
            if (targets.Any(t => t.Item2.Client == target))
                return Result.Fail(BackupError.InvalidArgument, $"rooms: {target} is named for two backup rooms");
            targets.Add((room, view));
        }
        return targets;
    }

    // Each setting on its own, so that one the room refuses (a device or a
    // button it does not have) leaves the others to be set.
    private async Task RestoreRoomAsync(BackupRoom saved, RoomView target, List<string> warnings, CancellationToken ct)
    {
        var client = target.Client;
        async Task Patch(string what, RoomPatch patch)
        {
            if (await ApplyRoomPatchAsync(client, patch, ct).ConfigureAwait(false) is { IsSuccess: false } refused)
                warnings.Add($"{client}: {what}: {refused.Failure.Detail}");
        }

        async Task Send<T>(string what, CoreCommand<T> command)
        {
            if (await link.SendAsync(command, ct).ConfigureAwait(false) is { IsSuccess: false } refused)
                warnings.Add($"{client}: {what}: {refused.Failure.Detail}");
        }

        if (saved.User is { } user)
            await Patch("user", new RoomPatch(User: user)).ConfigureAwait(false);
        if (saved.InputsEnabled is { } inputsEnabled)
            await Patch("inputsEnabled", new RoomPatch(InputsEnabled: inputsEnabled)).ConfigureAwait(false);
        if (saved.AudioControl is { } audioControl)
            await Patch("audioControl", new RoomPatch(AudioControl: audioControl)).ConfigureAwait(false);
        if (saved.OutputLatencyMs is { } latency)
            await Patch("outputLatencyMs", new RoomPatch(OutputLatencyMs: latency)).ConfigureAwait(false);
        if (saved.Equalizer is { } equalizer)
            await Patch("equalizer", new RoomPatch(Equalizer: equalizer)).ConfigureAwait(false);
        if (saved.MaxVolumeDb is { } maxVolumeDb)
            await Patch("maxVolumeDb", new RoomPatch(MaxVolumeDb: maxVolumeDb)).ConfigureAwait(false);

        // The rest the client keeps itself, so only a connected room takes it:
        // one warning for a room away, none when all it would get is its own name.
        if (target.Actual?.Connected != true)
        {
            if (saved.Name != target.Name || saved is not { AudioDeviceId: null, BufferMs: null, VolumeControl: null,
                    Normalization: null, DriftCorrection: null, Inputs: null, LedsOff: null, BluetoothQuality: null,
                    StandbyAfterSeconds: null, DeepSleepAfterSeconds: null })
                warnings.Add($"{client}: not connected, so the settings its client keeps were not restored");
            return;
        }
        if (saved.AudioDeviceId is { } device)
            await Patch("audioDeviceId", new RoomPatch(AudioDeviceId: device)).ConfigureAwait(false);
        if (saved.BufferMs is { } buffer)
            await Patch("bufferMs", new RoomPatch(BufferMs: buffer)).ConfigureAwait(false);
        if (saved.VolumeControl is not null || saved.Normalization is not null)
        {
            await Patch("volumeControl", new RoomPatch(VolumeControl: saved.VolumeControl,
                Normalization: saved.Normalization)).ConfigureAwait(false);
        }
        if (saved.DriftCorrection is { } drift)
            await Patch("driftCorrection", new RoomPatch(DriftCorrection: drift)).ConfigureAwait(false);
        await Patch("name", new RoomPatch(Name: saved.Name)).ConfigureAwait(false);
        foreach (var input in saved.Inputs ?? [])
            await Send($"input {input.Id}", new ClientSetInputBindings(client, input.Id, input.Bindings)).ConfigureAwait(false);
        if (saved.LedsOff is { } off)
            await Send("leds", new ClientSetLeds(client, off)).ConfigureAwait(false);
        if (saved.BluetoothQuality is { } quality)
            await Send("bluetooth", new ClientSetBluetoothQuality(client, quality)).ConfigureAwait(false);
        if (saved.StandbyAfterSeconds is not null || saved.DeepSleepAfterSeconds is not null)
        {
            await Send("power", new ClientSetPower(client, saved.StandbyAfterSeconds, saved.DeepSleepAfterSeconds))
                .ConfigureAwait(false);
        }
    }

    // --- the core ---------------------------------------------------------------

    // True when the core has saved settings it uses only after its restart.
    // The memory limit goes alone: it is checked against this machine's
    // memory, and a refusal must not keep the timings from being set.
    private async Task<bool> RestoreCoreAsync(CoreAudioSettings saved, List<string> warnings, CancellationToken ct)
    {
        var pending = false;
        var timings = await link.SendAsync(new AudioConfigure(saved.MinimumStartBufferMs, saved.ClientReadyTimeoutMs,
            saved.StartDelayMs, saved.SeekFlushLeadMs, saved.SeekFillLeadMs, null,
            saved.PauseDelayMs == 0 ? null : saved.PauseDelayMs, saved.MaxSampleRate, saved.MaxChannels,
            saved.PacketDurationMs, saved.TargetBufferMs, saved.DriftWindowMs, saved.CorrectionLimitPpm,
            saved.ConvergenceLimitPpm, saved.AudioControl, saved.Dither), ct).ConfigureAwait(false);
        if (timings.IsSuccess)
            pending = timings.Value.RestartPending is { Count: > 0 };
        else
            warnings.Add($"core: audio: {timings.Failure.Detail}");
        var memory = await link.SendAsync(new AudioConfigure(MemoryLimitMb: saved.MemoryLimitMb), ct).ConfigureAwait(false);
        if (memory.IsSuccess)
            pending = memory.Value.RestartPending is { Count: > 0 };
        else
            warnings.Add($"core: memoryLimitMb: {memory.Failure.Detail}");
        if (await link.SendAsync(new ResamplerConfigure(saved.Resampler), ct).ConfigureAwait(false) is
            { IsSuccess: false } resampler)
        {
            warnings.Add($"core: resampler: {resampler.Failure.Detail}");
        }
        return pending;
    }

    // --- the upload ---------------------------------------------------------------

    private static async Task<Result<(IFormCollection Form, IFormFile File), ApiRequestError>> ReadBackupFormAsync(
        HttpContext context)
    {
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = Backups.MaxBytes;
        if (!context.Request.HasFormContentType)
            return Result.Fail(ApiRequestError.InvalidRequest, "send the backup as multipart/form-data, field file");
        IFormCollection form;
        try
        {
            form = await context.Request.ReadFormAsync(new FormOptions { MultipartBodyLengthLimit = Backups.MaxBytes },
                context.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or BadHttpRequestException)
        {
            return Result.Fail(ApiRequestError.InvalidRequest, $"the upload: {e.Message}");
        }
        return form.Files.GetFile("file") is { } file
            ? (form, file)
            : Result.Fail(ApiRequestError.InvalidRequest, "field file is required");
    }

    private static Result<(ZipArchive Zip, BackupManifest Manifest), BackupError> OpenZip(Stream upload)
    {
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(upload, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException)
        {
            return Result.Fail(BackupError.InvalidArgument, "not a backup: the file is not a zip");
        }
        var manifest = Backups.ReadManifest(zip);
        if (manifest.IsSuccess)
            return (zip, manifest.Value);
        zip.Dispose();
        return manifest.Failure;
    }
}
