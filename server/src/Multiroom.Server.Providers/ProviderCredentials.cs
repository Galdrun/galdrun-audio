using System.Text.Json;
using Multiroom.Server.Abstractions;

namespace Multiroom.Server.Providers;

// One value of a service's own application (a client id, a secret).
public sealed record ProviderField(string Name, bool Required = false);

// A provider that runs only with an application's credentials: what they are
// called, and whether the config file names them: those entered win over it, as a whole.
public sealed record ProviderSetup(string DisplayName, bool InConfig, IReadOnlyList<ProviderField> Fields);

// As the API answers it: which values are set, never the values (rule 7).
public sealed record ProviderFieldView(string Name, bool Required, bool Set);

// Origin of those in use: api (entered), config, or none while nothing is set. InConfig: the config
// file has some too, used again once the entered ones are removed.
public sealed record ProviderSetupView(string Id, string DisplayName, bool Configured, bool Active, string Origin, bool InConfig,
    IReadOnlyList<ProviderFieldView> Fields);

// The applications' credentials entered through the API, in an owner-only
// file (<dataDirectory>/provider-credentials.json), as the AI keys are. They
// go in no log line and no answer.
public sealed class ProviderCredentials(string path)
{
    private static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>();

    private readonly Lock _lock = new();
    private volatile Dictionary<string, Dictionary<string, string>> _stored = Load(path);

    public IReadOnlyDictionary<string, string> Of(string id) => _stored.TryGetValue(id, out var values) ? values : None;

    // Replaces the provider's values; none forgets it.
    public Result<bool, ProviderError> Set(string id, IReadOnlyDictionary<string, string> values)
    {
        lock (_lock)
        {
            var next = new Dictionary<string, Dictionary<string, string>>(_stored);
            if (values.Count == 0)
                next.Remove(id);
            else
                next[id] = new Dictionary<string, string>(values);
            try
            {
                OwnerOnlyFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(next, JsonSerializerOptions.Web));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Result.Fail(ProviderError.Failed, $"the credentials cannot be written: {e.Message}");
            }
            _stored = next;
            return true;
        }
    }

    private static Dictionary<string, Dictionary<string, string>> Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllBytes(path),
                JsonSerializerOptions.Web) ?? [];
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
