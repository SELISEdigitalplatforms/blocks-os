using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Blocks.Billing;

public static class BillingGuardServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IBillingGuardClient"/> and <see cref="IBillingUsageReporter"/> (singletons). They ask billing through the <see cref="IBillingGuardBackend"/>
    /// the host registers when billing is configured; without one every operation proceeds (logged once).
    /// </summary>
    public static IServiceCollection AddBillingGuard(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IBillingGuardClient, BillingGuardClient>();
        services.TryAddSingleton<IBillingUsageReporter, BillingUsageReporter>();
        return services;
    }
}
