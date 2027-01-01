using System.Text.Json;
using Multiroom.Server.Abstractions;

namespace Multiroom.Server.Providers;

// A provider the owner activates first, as the API lists it: registered, and
// shown and asked for anything only while active.
public sealed record ProviderActivationView(string Id, string DisplayName, bool Active);

// Which providers that need it the owner activated or deactivated, kept in
// <dataDirectory>/providers.json. One not chosen yet has no entry. A file that
// cannot be read counts as none chosen and is replaced by the next choice.
public sealed class ProviderActivation(string path)
{
    private readonly Lock _lock = new();
    private volatile Dictionary<string, bool> _chosen = Load(path);

    public bool? Chosen(string id) => _chosen.TryGetValue(id, out var active) ? active : null;

    // Written before it is used, so a choice in effect is one the next start keeps.
    public Result<bool, ProviderError> Set(string id, bool active)
    {
        lock (_lock)
        {
            var next = new Dictionary<string, bool>(_chosen) { [id] = active };
            var temporary = path + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(next, JsonSerializerOptions.Web));
                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Result.Fail(ProviderError.Failed, $"the activation cannot be written: {e.Message}");
            }
            _chosen = next;
            return active;
        }
    }

    private static Dictionary<string, bool> Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllBytes(path), JsonSerializerOptions.Web) ?? [];
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
