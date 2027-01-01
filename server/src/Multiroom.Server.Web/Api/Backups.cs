using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Multiroom.Server.Abstractions;
using Multiroom.Server.Library;

namespace Multiroom.Server.Web.Api;

public enum BackupError
{
    // Not a backup, a part it does not hold, or one no server knows.
    InvalidArgument,

    // An import is already waiting for the server's restart.
    Conflict,

    // The database or a file could not be read or written.
    Failed,
}

// CanRestart: the server may stop and start itself again (not as a Windows service).
public sealed record BackupOptions(string DataDirectory, string ServerVersion, bool CanRestart);

// A part as a caller picks it: Group is server, core or clients; Secret marks
// the one that holds tokens, keys and passwords in plain text.
public sealed record BackupPart(string Id, string Group, bool Secret = false);

public sealed record BackupManifest(int Format, DateTimeOffset Created, string ServerVersion, int SchemaVersion,
    IReadOnlyList<string> Parts);

// A backup is a zip: manifest.json, each server table its own JSON
// (server/db/<table>.json: columns and rows), each server file as it is
// (server/files/<path>), and the core's and the rooms' settings as the API
// answers them (core/audio.json, clients/rooms.json). Only the user's data
// goes in, not library.db: the library index is rebuilt by a scan, and rows
// survive a schema change where the file would not. With a part that refers to
// the library goes what each id was (server/library.json), and an
// import translates its references to this library's ids (BackupReferences).
//
// An import replaces each part it is asked for. The core's and the rooms'
// parts are sent at once (ApiEndpoint.Backup); the server's are staged in
// <data>/restore/ and written at the next start, before any store has read
// them (ApplyPending), so nothing running writes its old state over them.
// What the import replaces is kept first in restore/before-import.zip.
public sealed partial class Backups(BackupOptions options, LibraryDatabase database,
    IHostApplicationLifetime lifetime, ILogger<Backups> log)
{
    public const int Format = 1;
    public const string CorePart = "coreAudio";
    public const string RoomsPart = "rooms";
    public const string CoreEntry = "core/audio.json";
    public const string RoomsEntry = "clients/rooms.json";

    // An upload, and any one entry of it, is read up to this size.
    public const long MaxBytes = 256L * 1024 * 1024;

    private const string ManifestEntry = "manifest.json";
    private const string LibraryEntry = "server/library.json";
    private const string RestoreDirectory = "restore";
    private const string PendingZip = "pending.zip";
    private const string PendingParts = "pending.json";
    private static readonly TimeSpan StopDelay = TimeSpan.FromSeconds(1);

    private sealed record Definition(string Id, string Group, bool Secret, string[] Tables, string[] Files);

    // The parts whose rows or files refer to the library.
    private static readonly HashSet<string> LibraryParts =
        ["playlists", "favorites", "likes", "bookPositions", "history", "timedPlays", "playback"];

    // Tables parents first: they are emptied in reverse and filled in order.
    private static readonly Definition[] Definitions =
    [
        new("playlists", "server", false, ["playlist_folder", "playlist", "playlist_item", "playlist_item_part"], []),
        new("favorites", "server", false, ["favorite", "favorite_part"], []),
        new("stations", "server", false, ["station_folder", "station"], []),
        new("likes", "server", false, ["liked", "liked_album_check"], []),
        new("users", "server", false, ["household_user", "server_profile", "profile_image"], []),
        new("bookPositions", "server", false, ["book_position"], []),
        new("history", "server", false, ["play_history"], []),
        new("timedPlays", "server", false, ["timed_play"], []),
        new("libraryFolders", "server", false, ["library_folder"], []),
        new("playback", "server", false, [], ["playback.json", "playback-positions.json"]),
        new("settings", "server", false, [], ["logging.json", "gui-settings.json", "providers.json", "core.json", "artwork/settings.json"]),
        new("ai", "server", false, [], ["ai/settings.json", "ai/instructions.json", "ai/mcp.json"]),
        new("secrets", "server", true, [],
            ["tidal/token.json", "qobuz/token.json", "provider-credentials.json", "ai/credentials.json", "ai/chatgpt-host.json", "library/credentials.json"]),
        new(CorePart, "core", false, [], []),
        new(RoomsPart, "clients", false, [], []),
    ];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    // The core's and the rooms' entries, read as the API wrote them; a field
    // a newer server added is passed over.
    private static readonly JsonSerializerOptions LiveJson = new(ApiJson.Options)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Skip,
    };

    public static IReadOnlyList<BackupPart> Parts { get; } =
        [.. Definitions.Select(d => new BackupPart(d.Id, d.Group, d.Secret))];

    // Set once an import is staged: the server stops and starts into it (Program.cs).
    public bool RestartRequested { get; private set; }

    public bool CanRestart => options.CanRestart;

    // Staged and not yet applied: another import of server parts waits for it.
    public bool ImportPending =>
        RestartRequested || File.Exists(Path.Combine(options.DataDirectory, RestoreDirectory, PendingParts));

    // Unknown ids refused by name; the order is the catalog's.
    public static Result<IReadOnlyList<string>, BackupError> PartsOf(IEnumerable<string> ids)
    {
        var asked = ids.Select(i => i.Trim()).Where(i => i.Length > 0).ToHashSet(StringComparer.Ordinal);
        if (asked.FirstOrDefault(a => Definitions.All(d => d.Id != a)) is { } unknown)
            return Result.Fail(BackupError.InvalidArgument, $"no backup part {unknown}");
        if (asked.Count == 0)
            return Result.Fail(BackupError.InvalidArgument, "name at least one part");
        return Definitions.Where(d => asked.Contains(d.Id)).Select(d => d.Id).ToList();
    }

    public static bool IsServerPart(string id) => Definitions.Any(d => d.Id == id && d.Group == "server");

    // The zip of the server parts named, with `live` (entry path to JSON) for
    // the core's and the rooms' parts.
    public Result<byte[], BackupError> Export(IReadOnlyList<string> parts, IReadOnlyDictionary<string, object> live)
    {
        try
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                var schema = WriteServerParts(zip, parts);
                foreach (var (path, value) in live)
                    Add(zip, path, JsonSerializer.SerializeToUtf8Bytes(value, ApiJson.Options));
                Add(zip, ManifestEntry, JsonSerializer.SerializeToUtf8Bytes(
                    new BackupManifest(Format, DateTimeOffset.UtcNow, options.ServerVersion, schema, parts), Json));
            }
            return buffer.ToArray();
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            return Result.Fail(BackupError.Failed, e.Message);
        }
    }

    // The manifest of a backup, with only the parts this server knows.
    public static Result<BackupManifest, BackupError> ReadManifest(ZipArchive zip)
    {
        if (zip.GetEntry(ManifestEntry) is not { } entry)
            return Result.Fail(BackupError.InvalidArgument, "not a backup: there is no manifest.json");
        try
        {
            var manifest = Read<BackupManifest>(entry);
            if (manifest is null || manifest.Format != Format)
                return Result.Fail(BackupError.InvalidArgument, $"backup format {manifest?.Format} is not {Format}");
            return manifest with { Parts = [.. manifest.Parts.Where(p => Definitions.Any(d => d.Id == p))] };
        }
        catch (Exception e) when (e is JsonException or InvalidDataException)
        {
            return Result.Fail(BackupError.InvalidArgument, $"manifest.json: {e.Message}");
        }
    }

    // The core's or the rooms' entry as T; null when the backup has none.
    public static T? ReadLive<T>(ZipArchive zip, string path)
        where T : class =>
        zip.GetEntry(path) is { } entry ? JsonSerializer.Deserialize<T>(ReadBytes(entry), LiveJson) : null;

    // The server parts written into restore/, what they replace saved before,
    // and the server restarted into them where it can be.
    public Result<bool, BackupError> Stage(Stream upload, IReadOnlyList<string> parts)
    {
        var directory = Path.Combine(options.DataDirectory, RestoreDirectory);
        var pendingParts = Path.Combine(directory, PendingParts);
        if (ImportPending)
            return Result.Fail(BackupError.Conflict, "an import is already waiting for the server's restart");
        var before = Export(parts, new Dictionary<string, object>());
        if (!before.IsSuccess)
            return Result.Fail(BackupError.Failed, $"what the import replaces could not be saved first: {before.Failure.Detail}");
        try
        {
            OwnerOnlyFile.Write(Path.Combine(directory, "before-import.zip"), before.Value);
            upload.Position = 0;
            using (var file = OwnerOnlyFile.Create(Path.Combine(directory, PendingZip + ".tmp")))
                upload.CopyTo(file);
            File.Move(Path.Combine(directory, PendingZip + ".tmp"), Path.Combine(directory, PendingZip), overwrite: true);
            File.WriteAllBytes(pendingParts, JsonSerializer.SerializeToUtf8Bytes(parts, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Result.Fail(BackupError.Failed, $"{directory}: {e.Message}");
        }
        var names = string.Join(", ", parts);
        LogStaged(log, names, options.CanRestart);
        if (!options.CanRestart)
            return false;
        RestartRequested = true;
        _ = Task.Delay(StopDelay, CancellationToken.None).ContinueWith(_ => lifetime.StopApplication(),
            CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        return true;
    }

    // At start, before the host is built: a staged import written over the
    // server's data. Null when none waits; else what was restored, or why
    // not (the staged zip is then kept as restore/failed.zip).
    public static Result<string, BackupError>? ApplyPending(string dataDirectory, string databasePath)
    {
        var directory = Path.Combine(dataDirectory, RestoreDirectory);
        var pendingParts = Path.Combine(directory, PendingParts);
        var pendingZip = Path.Combine(directory, PendingZip);
        if (!File.Exists(pendingParts))
            return null;
        Result<string, BackupError> result;
        try
        {
            var parts = JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(pendingParts), Json) ?? [];
            using var zip = ZipFile.OpenRead(pendingZip);
            result = Restore(zip, parts, dataDirectory, new LibraryDatabase(databasePath));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
                                      or InvalidDataException or SqliteException)
        {
            result = Result.Fail(BackupError.Failed, e.Message);
        }
        try
        {
            if (result.IsSuccess)
                File.Delete(pendingZip);
            else if (File.Exists(pendingZip))
                File.Move(pendingZip, Path.Combine(directory, "failed.zip"), overwrite: true);
            File.Delete(pendingParts);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Result.Fail(BackupError.Failed, $"{directory}: {e.Message}; remove {PendingParts} by hand");
        }
        return result;
    }

    // --- writing --------------------------------------------------------------

    // The schema version the tables are at.
    private int WriteServerParts(ZipArchive zip, IReadOnlyList<string> parts)
    {
        var chosen = Definitions.Where(d => parts.Contains(d.Id)).ToList();
        using var connection = database.Open();
        // One read transaction: every table from the same moment.
        using var transaction = connection.BeginTransaction();
        var schema = SchemaVersion(connection, transaction);
        foreach (var table in chosen.SelectMany(d => d.Tables))
            WriteTable(zip, connection, transaction, table);
        if (chosen.Any(d => LibraryParts.Contains(d.Id)))
            Add(zip, LibraryEntry, JsonSerializer.SerializeToUtf8Bytes(BackupReferences.Read(connection, transaction), ApiJson.Options));
        foreach (var file in chosen.SelectMany(d => d.Files))
        {
            var path = Path.Combine(options.DataDirectory, file);
            if (!File.Exists(path))
                continue;
            using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var target = zip.CreateEntry("server/files/" + file, CompressionLevel.Optimal).Open();
            source.CopyTo(target);
        }
        transaction.Commit();
        return schema;
    }

    private static void WriteTable(ZipArchive zip, SqliteConnection connection, SqliteTransaction transaction,
        string table)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // A table name from Definitions only.
        command.CommandText = $"SELECT * FROM \"{table}\"";
#pragma warning restore CA2100
        using var reader = command.ExecuteReader();
        using var stream = zip.CreateEntry($"server/db/{table}.json", CompressionLevel.Optimal).Open();
        using var json = new Utf8JsonWriter(stream);
        json.WriteStartObject();
        json.WriteStartArray("columns");
        for (var i = 0; i < reader.FieldCount; i++)
            json.WriteStringValue(reader.GetName(i));
        json.WriteEndArray();
        json.WriteStartArray("rows");
        while (reader.Read())
        {
            json.WriteStartArray();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                switch (reader.GetValue(i))
                {
                    case long l: json.WriteNumberValue(l); break;
                    case double d: json.WriteNumberValue(d); break;
                    case string s: json.WriteStringValue(s); break;
                    // A blob as {"base64": ...}: a string would come back as text.
                    case byte[] b:
                        json.WriteStartObject();
                        json.WriteBase64String("base64", b);
                        json.WriteEndObject();
                        break;
                    default: json.WriteNullValue(); break;
                }
            }
            json.WriteEndArray();
        }
        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static void Add(ZipArchive zip, string path, byte[] bytes)
    {
        using var stream = zip.CreateEntry(path, CompressionLevel.Optimal).Open();
        stream.Write(bytes);
    }

    // --- restoring --------------------------------------------------------------

    private static Result<string, BackupError> Restore(ZipArchive zip, IReadOnlyList<string> parts,
        string dataDirectory, LibraryDatabase database)
    {
        var manifest = ReadManifest(zip);
        if (!manifest.IsSuccess)
            return manifest.Failure;
        var chosen = Definitions.Where(d => d.Group == "server" && parts.Contains(d.Id) &&
                                            manifest.Value.Parts.Contains(d.Id)).ToList();
        var migrated = database.Migrate();
        if (!migrated.IsSuccess)
            return Result.Fail(BackupError.Failed, migrated.Failure.Detail);
        if (manifest.Value.SchemaVersion > migrated.Value)
        {
            return Result.Fail(BackupError.InvalidArgument,
                $"the backup is of schema {manifest.Value.SchemaVersion}; this server knows {migrated.Value}");
        }

        var tables = chosen.SelectMany(d => d.Tables).ToList();
        // A backup from before it named them is restored as it is.
        var named = chosen.Any(d => LibraryParts.Contains(d.Id)) && zip.GetEntry(LibraryEntry) is { } libraryEntry
            ? Read<BackupLibrary>(libraryEntry)
            : null;
        // The files that refer to the library, translated.
        var translated = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (tables.Count > 0 || named is not null)
        {
            using var connection = database.Open();
            // As Migrate does: a folder's parent may come after it, so the
            // keys are checked once everything is in, before the commit.
            Execute(connection, null, "PRAGMA foreign_keys = OFF");
            using var transaction = connection.BeginTransaction();
            var references = named is null ? null : new BackupReferences(connection, transaction, named);
            foreach (var table in Enumerable.Reverse(tables))
                Execute(connection, transaction, $"DELETE FROM \"{table}\"");
            foreach (var table in tables)
            {
                if (zip.GetEntry($"server/db/{table}.json") is { } entry)
                    InsertRows(connection, transaction, table, entry, references);
            }
            foreach (var file in chosen.Where(d => LibraryParts.Contains(d.Id)).SelectMany(d => d.Files))
            {
                if (references is not null && zip.GetEntry("server/files/" + file) is { } entry)
                    translated[file] = Encoding.UTF8.GetBytes(references.Translate(Encoding.UTF8.GetString(ReadBytes(entry))));
            }
            using (var check = connection.CreateCommand())
            {
                check.Transaction = transaction;
                check.CommandText = "PRAGMA foreign_key_check";
                using var violations = check.ExecuteReader();
                if (violations.Read())
                    return Result.Fail(BackupError.InvalidArgument, $"the backup breaks a foreign key in {violations.GetString(0)}");
            }
            transaction.Commit();
        }

        // A file the backup's part does not hold was not there when it was
        // made: replacing the part removes it here too.
        foreach (var definition in chosen)
        {
            foreach (var file in definition.Files)
            {
                var path = Path.Combine(dataDirectory, file);
                if (zip.GetEntry("server/files/" + file) is not { } entry)
                {
                    if (File.Exists(path))
                        File.Delete(path);
                    continue;
                }
                var bytes = translated.GetValueOrDefault(file) ?? ReadBytes(entry);
                if (definition.Secret)
                {
                    OwnerOnlyFile.Write(path, bytes);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(path + ".tmp", bytes);
                    File.Move(path + ".tmp", path, overwrite: true);
                }
            }
        }
        return string.Join(", ", chosen.Select(d => d.Id));
    }

    // The backup's columns this table still has; one it no longer has is
    // dropped, and one it gained takes its default. Library references are
    // translated by `references`.
    private static void InsertRows(SqliteConnection connection, SqliteTransaction transaction, string table,
        ZipArchiveEntry entry, BackupReferences? references)
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var info = connection.CreateCommand())
        {
            info.Transaction = transaction;
#pragma warning disable CA2100 // A table name from Definitions only.
            info.CommandText = $"SELECT name FROM pragma_table_info('{table}')";
#pragma warning restore CA2100
            using var reader = info.ExecuteReader();
            while (reader.Read())
                known.Add(reader.GetString(0));
        }
        if (known.Count == 0)
            return;

        using var document = JsonDocument.Parse(ReadBytes(entry));
        var columns = document.RootElement.GetProperty("columns").EnumerateArray().Select(c => c.GetString()!).ToList();
        var used = Enumerable.Range(0, columns.Count).Where(i => known.Contains(columns[i])).ToList();
        if (used.Count == 0)
            return;
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
#pragma warning disable CA2100 // Column names this table itself answered.
        insert.CommandText = $"INSERT INTO \"{table}\" ({string.Join(", ", used.Select(i => $"\"{columns[i]}\""))}) " +
                             $"VALUES ({string.Join(", ", used.Select(i => "$p" + i.ToString(CultureInfo.InvariantCulture)))})";
#pragma warning restore CA2100
        var parameters = used.ToDictionary(i => i, i => insert.Parameters.Add(new SqliteParameter { ParameterName = "$p" + i.ToString(CultureInfo.InvariantCulture) }));
        var provider = columns.IndexOf("provider_id");
        foreach (var row in document.RootElement.GetProperty("rows").EnumerateArray())
        {
            var values = row.EnumerateArray().ToList();
            var local = provider >= 0 && provider < values.Count && ValueOf(values[provider]) is LibraryCatalog.LocalProvider;
            foreach (var i in used)
            {
                var value = i < values.Count ? ValueOf(values[i]) : DBNull.Value;
                parameters[i].Value = value is string text && references is not null ? references.Translate(text, local) : value;
            }
            insert.ExecuteNonQuery();
        }
    }

    private static object ValueOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetInt64(out var l) => l,
        JsonValueKind.Number => value.GetDouble(),
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.True => 1L,
        JsonValueKind.False => 0L,
        JsonValueKind.Object when value.TryGetProperty("base64", out var b) => b.GetBytesFromBase64(),
        _ => DBNull.Value,
    };

    private static int SchemaVersion(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT IFNULL(MAX(version), 0) FROM schema_version";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // Constant statements and table names from Definitions only.
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }

    private static T? Read<T>(ZipArchiveEntry entry) => JsonSerializer.Deserialize<T>(ReadBytes(entry), Json);

    // An entry's bytes, refused past MaxBytes whatever its header says.
    private static byte[] ReadBytes(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxBytes)
            throw new InvalidDataException($"{entry.FullName} is larger than {MaxBytes} bytes");
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            if (buffer.Length + read > MaxBytes)
                throw new InvalidDataException($"{entry.FullName} is larger than {MaxBytes} bytes");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "backup import of {Parts} staged; restarting into it: {Restarting}")]
    private static partial void LogStaged(ILogger log, string parts, bool restarting);
}
