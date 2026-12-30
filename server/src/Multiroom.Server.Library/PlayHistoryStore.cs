using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Multiroom.Server.Abstractions;

namespace Multiroom.Server.Library;

// One item as it was played, in which zone and when: a track or a station, or
// an album, stored playlist or node imported as such from another system. An
// imported one has zone "" and the Unix epoch as its time, as neither is known.
// User is who was listening in the zone (phase 36), "" for the household.
public sealed record PlayedItem(long Id, string Zone, MediaItem Item, DateTimeOffset Played, string User = "") : IMediaEntry;

// The house's play history, in the library's database (Migrations/0012),
// house-wide with the zone on each row (the owner's decision, 2026-10-01). A
// row is a reference plus the item as JSON; nothing here resolves. Only the
// newest MaxRows rows are kept (rule 6): each write drops what fell out.
public sealed class PlayHistoryStore(LibraryDatabase database)
{
    public const int MaxRows = 10_000;

    private const string Columns = "SELECT id, zone, snapshot, played, user, kind FROM play_history";

    private static readonly JsonSerializerOptions Snapshot = new(JsonSerializerDefaults.Web);

    // User is the zone's at the moment the item became audible, "" for the
    // household; a user removed since is recorded as the household.
    public Result<PlayedItem, LibraryError> Record(string zone, MediaItem item, DateTimeOffset played,
        string user = UserStore.Household)
    {
        if (Unusable(item) is { } unusable)
            return unusable;
        var (kind, provider, id, _) = RefOf(item);
        return Run<PlayedItem>(c =>
        {
            using var transaction = c.BeginTransaction();
            using (var insert = Command(c, """
                INSERT INTO play_history (kind, zone, provider_id, provider_item_id, snapshot, played, user)
                VALUES ($kind, $zone, $provider, $item, $snapshot, $played,
                    COALESCE((SELECT name FROM household_user WHERE name = $user), ''))
                """, ("$kind", kind), ("$zone", zone), ("$provider", provider), ("$item", id),
                ("$snapshot", JsonSerializer.Serialize(item, item.GetType(), Snapshot)), ("$played", played.UtcTicks), ("$user", user)))
            {
                insert.Transaction = transaction;
                insert.ExecuteNonQuery();
            }
            long row;
            string recorded;
            using (var last = Command(c, "SELECT id, user FROM play_history WHERE id = last_insert_rowid()"))
            {
                last.Transaction = transaction;
                using var reader = last.ExecuteReader();
                reader.Read();
                (row, recorded) = (reader.GetInt64(0), reader.GetString(1));
            }
            using (var prune = Command(c, "DELETE FROM play_history WHERE id <= $below", ("$below", row - MaxRows)))
            {
                prune.Transaction = transaction;
                prune.ExecuteNonQuery();
            }
            transaction.Commit();
            return new PlayedItem(row, zone, item, new DateTimeOffset(played.UtcTicks, TimeSpan.Zero), recorded);
        });
    }

    // Another system's last played items, newest first, as the household's
    // plays older than every play here. An item the history already has is left
    // out, so an import can be repeated; so is what MaxRows leaves no room for.
    // Answers how many were added.
    public Result<int, LibraryError> Import(IReadOnlyList<MediaItem> items)
    {
        if (items.Count == 0)
            return Result.Fail(LibraryError.InvalidArgument, "items is empty");
        if (items.Select(Unusable).FirstOrDefault(u => u is not null) is { } unusable)
            return unusable;
        return Run<int>(c =>
        {
            using var transaction = c.BeginTransaction();
            // Rows are ordered by id, so older ones go below the lowest: 0 and
            // less where the history began with this server's first play.
            long next, last;
            using (var ids = Command(c, """
                SELECT COALESCE(MIN(id) - 1, $last), COALESCE(MAX(id), $last) FROM play_history
                """, ("$last", LastId(c, transaction))))
            {
                ids.Transaction = transaction;
                using var reader = ids.ExecuteReader();
                reader.Read();
                (next, last) = (reader.GetInt64(0), reader.GetInt64(1));
            }
            var added = 0;
            foreach (var item in items)
            {
                if (next <= last - MaxRows)
                    break;
                var (kind, provider, id, _) = RefOf(item);
                using var insert = Command(c, """
                    INSERT INTO play_history (id, kind, zone, provider_id, provider_item_id, snapshot, played, user)
                    SELECT $id, $kind, '', $provider, $item, $snapshot, $played, ''
                    WHERE NOT EXISTS (SELECT 1 FROM play_history
                        WHERE kind = $kind AND provider_id = $provider AND provider_item_id = $item)
                    """, ("$id", next), ("$kind", kind), ("$provider", provider), ("$item", id),
                    ("$snapshot", JsonSerializer.Serialize(item, item.GetType(), Snapshot)), ("$played", DateTimeOffset.UnixEpoch.UtcTicks));
                insert.Transaction = transaction;
                if (insert.ExecuteNonQuery() == 0)
                    continue;
                next--;
                added++;
            }
            transaction.Commit();
            return added;
        });
    }

    // The highest id given out so far, also when its row is gone.
    private static long LastId(SqliteConnection c, SqliteTransaction transaction)
    {
        using var last = Command(c, "SELECT COALESCE((SELECT seq FROM sqlite_sequence WHERE name = 'play_history'), 0)");
        last.Transaction = transaction;
        return (long)last.ExecuteScalar()!;
    }

    // The newest `limit` tracks played, newest first, house-wide.
    public Result<IReadOnlyList<Track>, LibraryError> RecentTracks(int limit) =>
        Run<IReadOnlyList<Track>>(c => Rows(c, Columns + " WHERE kind = 'track' ORDER BY id DESC LIMIT $limit",
            ("$limit", limit)).ConvertAll(p => (Track)p.Item));

    // One page, newest first, of one zone's plays or the house's, in a
    // user's scope (UserStore.Scope: the household's, a user's with the
    // household's, or everyone's; only: the user's own), and how many there
    // are. A play is one event, so nothing is merged.
    public Result<(IReadOnlyList<PlayedItem> Items, int Total), LibraryError> Page(string? zone, int offset, int limit,
        string? user = UserStore.Household, bool only = false) =>
        Run<(IReadOnlyList<PlayedItem>, int)>(c =>
        {
            var scope = UserStore.Canonical(c, null, user, everyone: true);
            if (!scope.IsSuccess)
                return scope.Failure;
            var where = " WHERE " + UserStore.Scope(scope.Value, only) + (zone is null ? "" : " AND zone = $zone");
            var items = Rows(c, Columns + where + " ORDER BY id DESC LIMIT $limit OFFSET $offset",
                ("$zone", zone), ("$user", scope.Value), ("$limit", limit), ("$offset", offset));
            using var count = Command(c, "SELECT COUNT(*) FROM play_history" + where, ("$zone", zone),
                ("$user", scope.Value));
            return (items, (int)(long)count.ExecuteScalar()!);
        });

    public Result<bool, LibraryError> Delete(long id) =>
        Run<bool>(c =>
        {
            using var delete = Command(c, "DELETE FROM play_history WHERE id = $id", ("$id", id));
            return delete.ExecuteNonQuery() > 0 ? true : Result.Fail(LibraryError.NotFound, $"no play {id}");
        });

    // One zone's plays or the house's, of one user's own (the household's
    // with "", everyone's with UserStore.Everyone); answers how many went.
    public Result<int, LibraryError> Clear(string? zone, string? user = UserStore.Household) =>
        Run<int>(c =>
        {
            var scope = UserStore.Canonical(c, null, user, everyone: true);
            if (!scope.IsSuccess)
                return scope.Failure;
            using var delete = Command(c, "DELETE FROM play_history WHERE " + UserStore.Scope(scope.Value, only: true) +
                (zone is null ? "" : " AND zone = $zone"), ("$zone", zone), ("$user", scope.Value));
            return delete.ExecuteNonQuery();
        });

    private static Failure<LibraryError>? Unusable(MediaItem item) => RefOf(item) switch
    {
        ("", _, _, _) => Result.Fail(LibraryError.InvalidArgument, "a play is of a track, album, station, playlist or node"),
        var (_, provider, id, title) when provider.Length == 0 || id.Length == 0 =>
            Result.Fail(LibraryError.InvalidArgument, $"{title} has no provider-scoped id"),
        _ => null,
    };

    // A stored playlist's provider is the household's own: "playlist".
    private static (string Kind, string Provider, string Id, string Title) RefOf(MediaItem item) => item switch
    {
        Track t => ("track", t.ProviderId, t.ProviderItemId, t.Title),
        Album a => ("album", a.ProviderId, a.ProviderItemId, a.Title),
        RadioStation s => ("station", s.ProviderId, s.ProviderItemId, s.Name),
        PlaylistRef p => ("playlist", "playlist", p.Id.ToString(CultureInfo.InvariantCulture), p.Name),
        MediaNode n => ("node", n.ProviderId, n.ProviderItemId, n.Title),
        _ => ("", "", "", ""),
    };

    private static MediaItem Read(string kind, string json) => kind switch
    {
        "album" => JsonSerializer.Deserialize<Album>(json, Snapshot)!,
        "station" => JsonSerializer.Deserialize<RadioStation>(json, Snapshot)!,
        "playlist" => JsonSerializer.Deserialize<PlaylistRef>(json, Snapshot)!,
        "node" => JsonSerializer.Deserialize<MediaNode>(json, Snapshot)!,
        _ => JsonSerializer.Deserialize<Track>(json, Snapshot)!,
    };

    private static List<PlayedItem> Rows(SqliteConnection c, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(c, sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<PlayedItem>();
        while (reader.Read())
        {
            rows.Add(new PlayedItem(reader.GetInt64(0), reader.GetString(1),
                Read(reader.GetString(5), reader.GetString(2)),
                new DateTimeOffset(reader.GetInt64(3), TimeSpan.Zero), reader.GetString(4)));
        }
        return rows;
    }

    private static SqliteCommand Command(SqliteConnection c, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = c.CreateCommand();
#pragma warning disable CA2100 // Only this class's own statements; every value is a parameter.
        command.CommandText = sql;
#pragma warning restore CA2100
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private Result<T, LibraryError> Run<T>(Func<SqliteConnection, Result<T, LibraryError>> run)
    {
        try
        {
            using var connection = database.Open();
            return run(connection);
        }
        catch (Exception e) when (e is SqliteException or JsonException)
        {
            return Result.Fail(LibraryError.UnusableDatabase, e.Message);
        }
    }
}
