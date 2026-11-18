using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Blocks.Distributed;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IDistributedLock"/>, <see cref="ILeaderLease"/>, <see cref="IDistributedSemaphore"/> and
    /// <see cref="IClusterSignal"/> as singletons on Redis. Requires Genesis' <c>ICacheClient</c> (registered by the
    /// Genesis application setup); Redis is reached only through <c>ICacheClient.CacheDatabase()</c>.
    /// </summary>
    public static IServiceCollection AddBlocksDistributed(this IServiceCollection services) =>
        services.AddBlocksDistributed(_ => { });

    /// <inheritdoc cref="AddBlocksDistributed(IServiceCollection)"/>
    public static IServiceCollection AddBlocksDistributed(this IServiceCollection services, Action<DistributedOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOptions<DistributedOptions>().Configure(configure);
        services.TryAddSingleton<IDistributedLock, RedisDistributedLock>();
        services.TryAddSingleton<ILeaderLease, RedisLeaderLease>();
        services.TryAddSingleton<IDistributedSemaphore, RedisDistributedSemaphore>();
        services.TryAddSingleton<IClusterSignal, RedisClusterSignal>();
        return services;
    }
}
