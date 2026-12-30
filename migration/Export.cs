using System.Text.Json;
using System.Text.Json.Serialization;

namespace Galdrun.Migration;

// Something to tell the user as it is.
public sealed class MigrationException(string message) : Exception(message);

public enum ItemKind { Track, Album, Station, Playlist, Folder }

// One Raumfeld item. Source is its section ("My Music", "Tidal", "RadioTime"), Id the id at TIDAL or TuneIn, and Path
// a local song's file (a folder's own path) below its share, "Share" being that share's (or folder's) name.
public sealed record Item(ItemKind Kind, string Source, string Title, string? Artist = null, string? Album = null,
    double? Seconds = null, string? Id = null, string? Share = null, string? Path = null)
{
    public override string ToString() => Artist is null ? $"{Title} ({Source})" : $"{Artist} - {Title} ({Source})";
}

// Count is what Raumfeld says the playlist holds: more than Items when it no longer finds some of them.
// Imported: one of the .m3u files Raumfeld found among the music, not made in its app.
public sealed record ExportedPlaylist(string Name, int Count, IReadOnlyList<Item> Items, bool Imported = false);

// What a Raumfeld system has, as it is saved to a file. LastPlayed is newest first, null in a file of an older version.
public sealed record Export(IReadOnlyList<ExportedPlaylist> Playlists, IReadOnlyList<Item> Favorites,
    IReadOnlyList<Item>? LastPlayed = null)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static async Task<Export> ReadAsync(Stream file) =>
        await JsonSerializer.DeserializeAsync<Export>(file, Json) ?? throw new MigrationException("the file is empty");

    public Task WriteAsync(Stream file) => JsonSerializer.SerializeAsync(file, this, Json);
}
