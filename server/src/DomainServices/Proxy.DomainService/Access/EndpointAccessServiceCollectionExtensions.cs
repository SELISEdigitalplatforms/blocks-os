using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Proxy.DomainService.Repositories;

namespace Proxy.DomainService.Access
{
    public static class EndpointAccessServiceCollectionExtensions
    {
        /// <summary>
        /// Registers <see cref="IEndpointAccessAuthorizer"/>. Idempotent, so every module that enforces a
        /// stored access policy (Proxy, Workflow) can call it from its own registration without caring
        /// which one ran first.
        /// </summary>
        public static IServiceCollection AddEndpointAccess(this IServiceCollection services)
        {
            services.TryAddSingleton<IPermissionRepository, PermissionRepository>();
            services.TryAddSingleton<IEndpointAccessAuthorizer, EndpointAccessAuthorizer>();
            services.TryAddSingleton<ICallerRolePermissions, CallerRolePermissions>();
            return services;
        }
    }
}
