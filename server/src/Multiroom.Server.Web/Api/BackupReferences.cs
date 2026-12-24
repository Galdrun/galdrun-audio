using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Multiroom.Server.Library;

namespace Multiroom.Server.Web.Api;

// The library's tracks as a backup names them. A saved reference
// ("track:<id>") is a number of the database it was made in; which file it
// meant is told by these. Added is the track's own instant: with the same id
// it is the same track, wherever its file is now.
internal sealed record BackupTrack(long Id, string Path, string? Fingerprint, long? Added);

// An album ("album:<id>") and whether it holds audiobook tracks: a book
// ("book:<id>") is its discs' albums, by the lowest of their ids.
internal sealed record BackupAlbum(long Id, string Title, string? Artist, int? Year, bool Audiobook);

internal sealed record BackupArtist(long Id, string Name);

internal sealed record BackupLibrary(IReadOnlyList<BackupTrack> Tracks, IReadOnlyList<BackupAlbum> Albums,
    IReadOnlyList<BackupArtist> Artists);

// What an import's library references mean in this database. A track found
// here, by its bytes or else its path, is referred to by its id here. One not
// (its folder not scanned yet, or its file away) keeps its id where that is
// free, else is given one no track has; either is left in forgotten_track, so
// the file gets it when a scan finds it. So nothing restored names another
// song, and nothing already here changes its id. An album or an artist is
// found by its names, and else recorded here for the scan to find.
internal sealed class BackupReferences(SqliteConnection connection, SqliteTransaction transaction,
    BackupLibrary library)
{
    private const string Local = LibraryCatalog.LocalProvider + ":";

    // Above every id a library gives: what was gone when the backup was made
    // stays nothing, rather than becoming whatever has its number here.
    private const long Nobody = 1L << 40;

    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };

    // By id; a file on disk comes before one that is away (Read).
    private readonly Dictionary<long, BackupTrack> _tracks =
        (library.Tracks ?? []).DistinctBy(t => t.Id).ToDictionary(t => t.Id);
    private readonly Dictionary<long, BackupAlbum> _albums =
        (library.Albums ?? []).DistinctBy(a => a.Id).ToDictionary(a => a.Id);
    private readonly Dictionary<long, BackupArtist> _artists =
        (library.Artists ?? []).DistinctBy(a => a.Id).ToDictionary(a => a.Id);
    private readonly ILookup<(string?, string), long> _books =
        (library.Albums ?? []).Where(a => a.Audiobook).ToLookup(BookOf, a => a.Id);
    private readonly Dictionary<long, long> _mapped = [];
    // The ids here already given to a track of the backup: two copies stay two.
    private readonly HashSet<long> _used = [];

    public static BackupLibrary Read(SqliteConnection connection, SqliteTransaction transaction)
    {
        return new BackupLibrary(
            Rows("""
                SELECT t.id, f.path, f.fingerprint, t.added FROM library_file f JOIN track t ON t.id = f.track_id
                UNION ALL SELECT track_id, path, fingerprint, NULL FROM forgotten_track
                """, r => new BackupTrack(r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetInt64(3))),
            Rows("""
                SELECT al.id, al.title, ar.name, al.year,
                    EXISTS (SELECT 1 FROM track t WHERE t.album_id = al.id AND t.media_type = 'audiobook')
                FROM album al LEFT JOIN artist ar ON ar.id = al.artist_id
                """, r => new BackupAlbum(r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetInt32(3), r.GetBoolean(4))),
            Rows("SELECT id, name FROM artist", r => new BackupArtist(r.GetInt64(0), r.GetString(1))));

        List<T> Rows<T>(string sql, Func<SqliteDataReader, T> read)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
#pragma warning disable CA2100 // The constants above.
            command.CommandText = sql;
#pragma warning restore CA2100
            using var reader = command.ExecuteReader();
            var rows = new List<T>();
            while (reader.Read())
                rows.Add(read(reader));
            return rows;
        }
    }

    // A column's text or a file's: a reference, JSON that holds some, or
    // anything else, which is answered as it is. `local`: it stands beside the
    // library's provider id, so "track:<id>" is one of its tracks, and an
    // album, an artist or a book is its own too.
    public string Translate(string text, bool local = false)
    {
        if (local && Reference(text) is { } reference)
            return reference;
        if (text.StartsWith(Local, StringComparison.Ordinal) && Reference(text[Local.Length..]) is { } full)
            return Local + full;
        if (text.Length == 0 || text[0] is not ('{' or '['))
            return text;
        try
        {
            var json = JsonNode.Parse(text, documentOptions: Strict);
            return Walk(json) ? json!.ToJsonString() : text;
        }
        catch (JsonException)
        {
            // A title that begins like JSON.
            return text;
        }
    }

    // Whether anything in it changed.
    private bool Walk(JsonNode? node)
    {
        var changed = false;
        if (node is JsonArray array)
        {
            for (var i = 0; i < array.Count; i++)
            {
                if (Changed(array[i], false) is { } text)
                    (array[i], changed) = (text, true);
                else
                    changed |= Walk(array[i]);
            }
        }
        else if (node is JsonObject item)
        {
            var local = item["providerId"] is JsonValue provider && provider.TryGetValue<string>(out var id) &&
                id == LibraryCatalog.LocalProvider;
            foreach (var (name, value) in item.ToList())
            {
                if (Changed(value, local) is { } text)
                    (item[name], changed) = (text, true);
                else
                    changed |= Walk(value);
            }
        }
        return changed;
    }

    private string? Changed(JsonNode? node, bool local) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) &&
        Translate(text, local) is var translated && translated != text
            ? translated
            : null;

    // The library's own reference as it is here; null for one without an id
    // (a genre, a folder) or no reference at all.
    private string? Reference(string text)
    {
        var colon = text.IndexOf(':', StringComparison.Ordinal) + 1;
        if (colon == 0 || !long.TryParse(text.AsSpan(colon), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            return null;
        long? here = text[..colon] switch
        {
            LibraryCatalog.TrackPrefix => Map(id),
            LibraryCatalog.AlbumPrefix => Album(id),
            LibraryCatalog.BookPrefix => Book(id),
            LibraryCatalog.ArtistPrefix or LibraryCatalog.ArtistAlbumsPrefix or LibraryCatalog.ArtistTracksPrefix => Artist(id),
            _ => null,
        };
        return here is { } mapped ? text[..colon] + mapped.ToString(CultureInfo.InvariantCulture) : null;
    }

    private static long Gone(long id) => id < Nobody ? id + Nobody : id;

    private long Artist(long id) => _artists.TryGetValue(id, out var artist) ? ArtistNamed(artist.Name, id) : Gone(id);

    // Found by name, as LibraryWriter does; else recorded, under the id it
    // had where that is free.
    private long ArtistNamed(string name, long? id) =>
        Scalar("SELECT id FROM artist WHERE name = $name", ("$name", name)) ??
        Scalar("""
            INSERT INTO artist (id, name)
                VALUES ((SELECT $id WHERE NOT EXISTS (SELECT 1 FROM artist WHERE id = $id)), $name) RETURNING id
            """, ("$id", id), ("$name", name))!.Value;

    private long Album(long id)
    {
        if (!_albums.TryGetValue(id, out var album))
            return Gone(id);
        long? artist = album.Artist is { } name
            ? ArtistNamed(name, _artists.Values.FirstOrDefault(a => a.Name == name)?.Id)
            : null;
        return Scalar("SELECT id FROM album WHERE title = $title AND artist_id IS $artist", ("$title", album.Title),
                ("$artist", artist)) ??
            Scalar("""
                INSERT INTO album (id, title, artist_id, year)
                    VALUES ((SELECT $id WHERE NOT EXISTS (SELECT 1 FROM album WHERE id = $id)), $title, $artist, $year)
                    RETURNING id
                """, ("$id", id), ("$title", album.Title), ("$artist", artist), ("$year", album.Year))!.Value;
    }

    private long Book(long id) =>
        _albums.TryGetValue(id, out var album) && _books[BookOf(album)].ToList() is { Count: > 0 } discs
            ? discs.Min(Album)
            : Gone(id);

    // What makes albums one book (LibraryCatalog.Books).
    private static (string?, string) BookOf(BackupAlbum album) =>
        (album.Artist?.ToUpperInvariant(), LibraryCatalog.BookTitle(album.Title).Title.ToUpperInvariant());

    private long Map(long id)
    {
        if (!_mapped.TryGetValue(id, out var here))
        {
            here = Find(id);
            _mapped[id] = here;
            _used.Add(here);
        }
        return here;
    }

    private long Find(long id)
    {
        var track = _tracks.GetValueOrDefault(id);
        if (track is not null)
        {
            if (track.Added is { } added && !_used.Contains(id) &&
                Scalar("SELECT 1 FROM track WHERE id = $id AND added = $added", ("$id", id), ("$added", added)) is not null)
            {
                return id;
            }
            if (Here(track) is { } found)
                return found;
        }

        var taken = _used.Contains(id) || Scalar("""
            SELECT 1 WHERE EXISTS (SELECT 1 FROM track WHERE id = $id)
                OR EXISTS (SELECT 1 FROM forgotten_track WHERE track_id = $id)
            """, ("$id", id)) is not null;
        // Above every id of either database, so it is nobody's.
        var kept = taken
            ? Math.Max(Scalar("""
                SELECT MAX(IFNULL((SELECT seq FROM sqlite_sequence WHERE name = 'track'), 0),
                    IFNULL((SELECT MAX(track_id) FROM forgotten_track), 0))
                """)!.Value, _tracks.Keys.Append(id).Max()) + 1
            : id;
        if (track is not null)
        {
            Scalar("INSERT OR IGNORE INTO forgotten_track (path, fingerprint, track_id) VALUES ($path, $fingerprint, $id)",
                ("$path", track.Path), ("$fingerprint", track.Fingerprint), ("$id", kept));
        }
        // A new track must not be given it.
        Scalar("""
            INSERT INTO sqlite_sequence (name, seq)
                SELECT 'track', 0 WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name = 'track');
            UPDATE sqlite_sequence SET seq = MAX(seq, $id) WHERE name = 'track';
            """, ("$id", kept));
        return kept;
    }

    // As LibraryWriter.Recall chooses: the same bytes before the same path.
    private long? Here(BackupTrack track)
    {
        using var command = Command("""
            SELECT track_id FROM (
                SELECT track_id, path, fingerprint FROM library_file WHERE track_id IS NOT NULL
                UNION ALL SELECT track_id, path, fingerprint FROM forgotten_track)
            WHERE path = $path OR fingerprint = $fingerprint
            ORDER BY fingerprint IS $fingerprint DESC, path = $path DESC, track_id = $id DESC
            """, ("$path", track.Path), ("$fingerprint", track.Fingerprint), ("$id", track.Id));
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!_used.Contains(reader.GetInt64(0)))
                return reader.GetInt64(0);
        }
        return null;
    }

    private long? Scalar(string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        return command.ExecuteScalar() is long value ? value : null;
    }

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // Constant SQL; every value is a parameter.
        command.CommandText = sql;
#pragma warning restore CA2100
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }
}
