using Blocks.Genesis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Blocks.Hosting.Configuration;

/// <summary>
/// Registers an area's services so every service that takes <see cref="IConfiguration"/> reads the area's view
/// (<see cref="AreaConfiguration.For"/>) instead of the root.
/// </summary>
public static class AreaViewRegistration
{
    /// <summary>
    /// Runs <paramref name="register"/> against <paramref name="services"/>, then rewrites the descriptors it added: a
    /// type registration whose implementation constructor takes <see cref="IConfiguration"/> becomes a factory that
    /// builds it with <paramref name="areaView"/>. <c>IConsumer&lt;T&gt;</c> and <see cref="IHostedService"/> type
    /// registrations stay as they are, because Genesis's routing table ignores factories. Descriptors that were already
    /// in <paramref name="services"/> are left alone, and <c>register</c> sees the real collection, so <c>TryAdd</c> and
    /// framework registrations such as <c>AddHttpClient</c> behave as if called directly (a scratch collection copied over
    /// would duplicate the HttpClient factory plumbing).
    /// <para>
    /// Limitations: factory and instance registrations added by <paramref name="register"/> are not rewritten; one that
    /// resolves <see cref="IConfiguration"/> from the provider gets the root configuration, so register it with the view
    /// explicitly. The kept <c>IConsumer&lt;T&gt;</c> and <see cref="IHostedService"/> type registrations whose
    /// constructors take <see cref="IConfiguration"/> also get the root configuration, not the area view.
    /// </para>
    /// An optional <paramref name="implementationFilter"/> limits
    /// which implementation types are rewritten.
    /// </summary>
    public static IServiceCollection AddWithAreaView(
        this IServiceCollection services, IConfiguration areaView, Action<IServiceCollection> register,
        Func<Type, bool>? implementationFilter = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(areaView);
        ArgumentNullException.ThrowIfNull(register);

        var before = new HashSet<ServiceDescriptor>(services, ReferenceEqualityComparer.Instance as IEqualityComparer<ServiceDescriptor>);
        register(services);

        for (var index = 0; index < services.Count; index++)
        {
            var descriptor = services[index];
            if (before.Contains(descriptor)
                || descriptor.IsKeyedService
                || descriptor.ImplementationType is not { } implementation
                || IsKeptAsType(descriptor.ServiceType)
                || (implementationFilter is not null && !implementationFilter(implementation))
                || !TakesConfiguration(implementation))
                continue;

            services[index] = new ServiceDescriptor(
                descriptor.ServiceType, sp => ActivatorUtilities.CreateInstance(sp, implementation, areaView), descriptor.Lifetime);
        }

        return services;
    }

    private static bool IsKeptAsType(Type serviceType) =>
        serviceType == typeof(IHostedService)
        || (serviceType.IsGenericType && serviceType.GetGenericTypeDefinition() == typeof(IConsumer<>));

    private static bool TakesConfiguration(Type implementation) =>
        implementation.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(IConfiguration)));
}
