using System.Text.Json;
using System.Text.Json.Serialization;

namespace Multiroom.App;

// Show offline rooms (Settings → App), in the zone switcher and Zone Setup: as the others, not at all, or greyed out.
[JsonConverter(typeof(JsonStringEnumConverter<OfflineRooms>))]
public enum OfflineRooms { Yes, No, GreyedOut }

// Only presentation preferences. Bearer tokens never enter this type or file.
// The server id is the mDNS instance name of the chosen server; the address
// is the last one that worked there, the fallback when no announcement
// answers on the next start. RecentSearches are the Search page's, by kind. The rest are the Settings page's; Language
// is absent until one is picked (the phone's then).
public sealed record Preferences(string Address, string? ActiveZone = null, string? ServerId = null, bool ShowPerformance = false,
    bool PlayNowKeepsQueue = false, IReadOnlyDictionary<string, IReadOnlyList<string>>? RecentSearches = null, bool ShowAssistant = false,
    bool ShowCommandSteps = true, bool CloseMenuOnPick = true, bool ClearStopsPlaying = false, string? Language = null,
    OfflineRooms OfflineRooms = OfflineRooms.GreyedOut)
{
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Branding.Name, "Controller", "settings.json");
    public static async Task<Preferences?> LoadAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return null;
        using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<Preferences>(stream, cancellationToken: ct);
    }
    // Only the language, at once: it is needed before the first text is made. Unreadable: none picked.
    public static string? ReadLanguage(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var json = JsonDocument.Parse(File.ReadAllBytes(path));
            return json.RootElement.TryGetProperty(nameof(Language), out var language) && language.ValueKind == JsonValueKind.String ? language.GetString() : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
    public async Task SaveAsync(string path, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(this), ct);
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
