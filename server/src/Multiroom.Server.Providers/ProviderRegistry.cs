using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Multiroom.Server.Abstractions;

namespace Multiroom.Server.Providers;

// One provider to be started: its id, and how to make it. Each provider ships
// an AddXxx() extension that calls AddProvider; the host calls that and
// nothing else changes. With LinkedBefore the owner activates it first
// (ProviderActivation); true from it says its account was linked already, which
// activates one never chosen, so an update takes no account away. With Setup
// Create answers null while no application's credentials are set: then there
// is no such provider until they are entered (ConfigureAsync).
public sealed record ProviderRegistration(string Id, Func<IServiceProvider, IProvider?> Create,
    Func<bool>? LinkedBefore = null, ProviderSetup? Setup = null);

public static class ProviderServiceCollectionExtensions
{
    public static IServiceCollection AddProvider(this IServiceCollection services, string id,
        Func<IServiceProvider, IProvider?> create, Func<bool>? linkedBefore = null, ProviderSetup? setup = null) =>
        services.AddSingleton(new ProviderRegistration(id, create, linkedBefore, setup));
}

// Every registered provider, started once when the host starts, in
// registration order.
//
// A provider that fails to start disables itself, not the server: its
// constructor threw, it reports another id than it was registered under, or
// its capabilities and interfaces disagree. It is logged, reported Disabled
// with the reason, and asked for nothing. An id registered twice is a
// composition bug, so the server refuses to start and names it.
//
// One that needs activating is started all the same, but while it is not
// active it is in no list and answers nothing: only Activations names it.
//
// The list changes only as a provider's credentials are entered, replaced
// whole; readers never lock.
public sealed partial class ProviderRegistry(
    IEnumerable<ProviderRegistration> registrations,
    IServiceProvider services,
    ILogger<ProviderRegistry> log,
    ProviderActivation? activation = null,
    ProviderCredentials? credentials = null) : IHostedService, IAsyncDisposable
{
    private readonly SemaphoreSlim _configuring = new(1);
    // Replaced by one with other credentials, but perhaps still asked: disposed with the registry.
    private readonly List<IProvider> _retired = [];
    private List<ProviderRegistration> _all = [];
    private volatile IReadOnlyList<Entry> _entries = [];

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var all = registrations.ToList();
        var twice = all.GroupBy(r => r.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (twice is not null)
            throw new InvalidOperationException($"provider id {twice.Key} is registered twice");

        var entries = new List<Entry>(all.Count);
        foreach (var registration in all)
        {
            if (await Start(registration).ConfigureAwait(false) is not { } entry)
                continue;
            entries.Add(entry);
            if (activation is not null && registration.LinkedBefore?.Invoke() == true && activation.Chosen(registration.Id) is null)
                activation.Set(registration.Id, true);
        }
        _all = all;
        _entries = entries;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    // Every active id, disabled ones included, in registration order.
    public IReadOnlyList<string> Ids => [.. _entries.Where(IsActive).Select(e => e.Id)];

    // Registered, active or not: a setting that names it stays valid.
    public bool Knows(string id) => _entries.Any(e => e.Id == id);

    // The providers the owner activates first, in registration order.
    public IReadOnlyList<ProviderActivationView> Activations =>
        [.. _entries.Where(e => e.Activated).Select(View)];

    public Result<ProviderActivationView, ProviderError> Activate(string id, bool active)
    {
        if (_entries.FirstOrDefault(e => e.Id == id && e.Activated) is not { } entry || activation is null)
            return Result.Fail(ProviderError.NotFound, $"no provider {id} to activate");
        var set = activation.Set(id, active);
        return set.IsSuccess ? View(entry) : set.Failure;
    }

    // The providers that need an application's credentials, set or not.
    public IReadOnlyList<ProviderSetupView> Setups => [.. _all.Where(r => r.Setup is not null).Select(SetupView)];

    // Sets the application's credentials and starts the provider with them, at
    // once. A value left out stays, an empty one is cleared; with none left
    // the provider is gone.
    public async Task<Result<ProviderSetupView, ProviderError>> ConfigureAsync(string id, IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken)
    {
        if (_all.FirstOrDefault(r => r.Id == id) is not { Setup: { } setup } registration || credentials is null)
            return Result.Fail(ProviderError.NotFound, $"no provider {id} to set up");
        if (setup.FromConfig)
            return Result.Fail(ProviderError.InvalidArgument, $"{id} is set up in the config file; change it there");
        if (values.Keys.FirstOrDefault(k => setup.Fields.All(f => f.Name != k)) is { } unknown)
            return Result.Fail(ProviderError.InvalidArgument, $"{unknown}: not a value of {id}");
        await _configuring.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var next = new Dictionary<string, string>(credentials.Of(id));
            foreach (var (name, value) in values)
            {
                if (string.IsNullOrWhiteSpace(value))
                    next.Remove(name);
                else
                    next[name] = value.Trim();
            }
            if (next.Count > 0 && setup.Fields.FirstOrDefault(f => f.Required && !next.ContainsKey(f.Name)) is { } missing)
                return Result.Fail(ProviderError.InvalidArgument, $"{missing.Name} is required");
            var set = credentials.Set(id, next);
            if (!set.IsSuccess)
                return set.Failure;
            var entry = await Start(registration).ConfigureAwait(false);
            var old = _entries.FirstOrDefault(e => e.Id == id);
            if (old?.Provider is { } replaced)
                _retired.Add(replaced);
            _entries = [.. _all.Select(r => r.Id == id ? entry : _entries.FirstOrDefault(e => e.Id == r.Id)).OfType<Entry>()];
            return SetupView(registration);
        }
        finally
        {
            _configuring.Release();
        }
    }

    private ProviderSetupView SetupView(ProviderRegistration registration)
    {
        var setup = registration.Setup!;
        var stored = credentials?.Of(registration.Id);
        var entry = _entries.FirstOrDefault(e => e.Id == registration.Id);
        return new ProviderSetupView(registration.Id, setup.DisplayName, entry is not null, entry is not null && IsActive(entry),
            setup.FromConfig ? "config" : stored is { Count: > 0 } ? "api" : "none",
            [.. setup.Fields.Select(f => new ProviderFieldView(f.Name, f.Required, !setup.FromConfig && stored?.ContainsKey(f.Name) == true))]);
    }

    private bool IsActive(Entry entry) =>
        !entry.Activated || activation is null || activation.Chosen(entry.Id) == true;

    private ProviderActivationView View(Entry entry) =>
        new(entry.Id, entry.Provider?.DisplayName ?? entry.Id, IsActive(entry));

    // The provider as the capability asked for: IProvider itself, or one of the
    // capability interfaces.
    public Result<T, ProviderError> Get<T>(string id)
        where T : class
    {
        var entry = _entries.FirstOrDefault(e => e.Id == id);
        if (entry is null)
            return Result.Fail(ProviderError.NotFound, $"no provider {id}");
        if (!IsActive(entry))
            return Result.Fail(ProviderError.Unavailable, $"provider {id} is not activated on this server");
        if (entry.Provider is null)
            return Result.Fail(ProviderError.Unavailable, $"provider {id} is disabled: {entry.Reason}");
        if (entry.Provider is not T capability)
            return Result.Fail(ProviderError.Unavailable, $"provider {id} is no {typeof(T).Name}");
        return capability;
    }

    // Every active provider's status, in registration order, disabled ones
    // included. A provider whose status call throws is reported Unavailable.
    public async Task<IReadOnlyList<(string Id, ProviderStatus Status)>> GetStatusesAsync(
        CancellationToken cancellationToken) =>
        await Task.WhenAll(_entries.Where(IsActive).Select(async e =>
            (e.Id, e.Provider is null
                ? new ProviderStatus(ProviderState.Disabled, e.Reason)
                : await StatusOf(e.Provider, cancellationToken).ConfigureAwait(false)))).ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        foreach (var entry in _entries)
            await DisposeProvider(entry.Provider).ConfigureAwait(false);
        foreach (var provider in _retired)
            await DisposeProvider(provider).ConfigureAwait(false);
        _retired.Clear();
        _entries = [];
        _configuring.Dispose();
    }

    // Null for a provider without its credentials.
    private async Task<Entry?> Start(ProviderRegistration registration)
    {
        IProvider? provider;
        try
        {
            provider = registration.Create(services);
        }
#pragma warning disable CA1031 // A provider's fault is that provider's outage, never the server's.
        catch (Exception e)
#pragma warning restore CA1031
        {
            return Disable(registration, e.Message);
        }

        if (provider is null)
            return null;

        var refusal = provider.Id != registration.Id
            ? $"registered as {registration.Id} but reports {provider.Id}"
            : Disagreement(provider);
        if (refusal is not null)
        {
            await DisposeProvider(provider).ConfigureAwait(false);
            return Disable(registration, refusal);
        }

        LogStarted(log, provider.Id, provider.DisplayName, provider.Capabilities);
        return new Entry(provider.Id, provider, "", registration.LinkedBefore is not null);
    }

    private Entry Disable(ProviderRegistration registration, string reason)
    {
        LogDisabled(log, registration.Id, reason);
        return new Entry(registration.Id, null, reason, registration.LinkedBefore is not null);
    }

    private static string? Disagreement(IProvider provider)
    {
        (ProviderCapabilities Flag, bool Implemented)[] checks =
        [
            (ProviderCapabilities.Search, provider is ISearchProvider),
            (ProviderCapabilities.Browse, provider is IBrowseProvider),
            (ProviderCapabilities.Stream, provider is IStreamResolver),
            (ProviderCapabilities.LiveStream, provider is ILiveStreamResolver),
            (ProviderCapabilities.Artwork, provider is IArtworkProvider),
            (ProviderCapabilities.Expand, provider is IContainerExpander),
        ];
        var wrong = checks.Where(c => provider.Capabilities.HasFlag(c.Flag) != c.Implemented).Select(c => c.Flag)
            .ToList();
        return wrong.Count == 0 ? null : $"capabilities and interfaces disagree on {string.Join(", ", wrong)}";
    }

    private static async Task<ProviderStatus> StatusOf(IProvider provider, CancellationToken cancellationToken)
    {
        try
        {
            return await provider.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A provider's fault is that provider's outage, never the server's.
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            return new ProviderStatus(ProviderState.Unavailable, e.Message);
        }
    }

    private static async ValueTask DisposeProvider(IProvider? provider)
    {
        if (provider is IAsyncDisposable asyncDisposable)
            await asyncDisposable.DisposeAsync().ConfigureAwait(false);
        else if (provider is IDisposable disposable)
            disposable.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "provider {Id} ({DisplayName}) started: {Capabilities}")]
    private static partial void LogStarted(ILogger log, string id, string displayName,
        ProviderCapabilities capabilities);

    [LoggerMessage(Level = LogLevel.Warning, Message = "provider {Id} failed to start and is disabled: {Reason}")]
    private static partial void LogDisabled(ILogger log, string id, string reason);

    // Provider is null when disabled; Reason says why. Activated: only after the owner activated it.
    private sealed record Entry(string Id, IProvider? Provider, string Reason, bool Activated);
}
