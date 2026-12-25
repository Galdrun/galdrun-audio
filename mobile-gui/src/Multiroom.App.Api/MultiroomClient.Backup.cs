using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Multiroom.App.Api;

// The server's backup (GET backup/parts, GET backup?parts=, POST backup/inspect and backup/import): a zip of the parts
// picked, and back. A refusal carries the server's own message (not a backup, a part it lacks, a room that is not
// there): it names only what the app sent, never a secret.
public sealed partial class MultiroomClient
{
    private static readonly TimeSpan BackupWait = TimeSpan.FromMinutes(5);

    public async Task<JsonElement> BackupPartsAsync(CancellationToken ct) =>
        (await SendAsync(HttpMethod.Get, "backup/parts", null, ct).ConfigureAwait(false))?.Clone() ?? default;

    public Task<byte[]> ExportBackupAsync(IEnumerable<string> parts, CancellationToken ct) =>
        ZipAsync("backup?parts=" + Escape(string.Join(",", parts)), ct);

    // Everything for a bug report: logs, state and config of the server, the core and every client.
    public Task<byte[]> DiagnosticsAsync(CancellationToken ct) => ZipAsync("diagnostics", ct);

    private async Task<byte[]> ZipAsync(string path, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(BackupWait);
        using var request = Request(HttpMethod.Get, path);
        using var response = await BackupAsync(request, timeout.Token).ConfigureAwait(false);
        return await BodyAsync(() => response.Content.ReadAsByteArrayAsync(timeout.Token), timeout.Token).ConfigureAwait(false);
    }

    // What a backup holds: its parts, its rooms and the rooms here to give their settings to.
    public Task<JsonElement> InspectBackupAsync(byte[] zip, CancellationToken ct) =>
        UploadBackupAsync("backup/inspect", zip, [], ct);

    // Rooms: each backup room's client id to the room here that takes its settings ("" for none).
    public Task<JsonElement> ImportBackupAsync(byte[] zip, IEnumerable<string> parts, IReadOnlyDictionary<string, string>? rooms,
        CancellationToken ct)
    {
        var fields = new List<(string, string)> { ("parts", string.Join(",", parts)) };
        if (rooms is not null) fields.Add(("rooms", JsonSerializer.Serialize(rooms)));
        return UploadBackupAsync("backup/import", zip, fields, ct);
    }

    private async Task<JsonElement> UploadBackupAsync(string path, byte[] zip, IEnumerable<(string Name, string Value)> fields,
        CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(BackupWait);
        using var request = Request(HttpMethod.Post, path);
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(zip);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        form.Add(file, "file", "backup.zip");
        foreach (var (name, value) in fields) form.Add(new StringContent(value), name);
        request.Content = form;
        using var response = await BackupAsync(request, timeout.Token).ConfigureAwait(false);
        try { return (await BodyAsync(() => response.Content.ReadFromJsonAsync<JsonElement>(Json, timeout.Token), timeout.Token).ConfigureAwait(false)).Clone(); }
        catch (JsonException) { throw new ApiException(response.StatusCode, "invalidResponse", "The server returned an unexpected response."); }
    }

    // As OpenAsync, but a backup's refusal (400, 409) says the server's reason.
    private async Task<HttpResponseMessage> BackupAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try { return await OpenAsync(request, ct).ConfigureAwait(false); }
        catch (ApiException e) when (e.Status is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Conflict
                                         && e.ServerMessage is { Length: > 0 } message)
        { throw new ApiException(e.Status, e.Code, message); }
    }
}
