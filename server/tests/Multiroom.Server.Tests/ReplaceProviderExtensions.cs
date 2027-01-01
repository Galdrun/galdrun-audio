using Microsoft.Extensions.DependencyInjection;
using Multiroom.Server.Abstractions;
using Multiroom.Server.Providers;

namespace Multiroom.Server.Tests;

internal static class ReplaceProviderExtensions
{
    // A provider the host registers, in a test's own version, which needs no activating.
    public static void ReplaceProvider(this IServiceCollection services, string id, Func<IServiceProvider, IProvider> create)
    {
        services.Remove(services.Single(d => d.ImplementationInstance is ProviderRegistration r && r.Id == id));
        services.AddProvider(id, create);
    }
}
