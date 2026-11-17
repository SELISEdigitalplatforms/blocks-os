using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Storage.DomainService.ContentAccess
{
    internal static class ContentAccessServiceCollectionExtensions
    {
        /// <summary>Logic's content access: the policy repository (<c>ContentAccessPolicies</c>, <c>ContentAuditLogs</c>) and the resolver. Idempotent.</summary>
        internal static IServiceCollection AddContentAccess(this IServiceCollection services)
        {
            services.TryAddSingleton<IContentAccessRepository, ContentAccessRepository>();
            services.TryAddSingleton<IContentAccessResolver, ContentAccessResolver>();
            return services;
        }
    }
}
