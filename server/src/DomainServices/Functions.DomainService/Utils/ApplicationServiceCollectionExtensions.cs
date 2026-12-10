using Blocks.Secrets;
using Functions.DomainService.Services;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Actions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Functions.DomainService.Utils
{
    public static class ApplicationServiceCollectionExtensions
    {
        /// <summary>Called by both Api and Worker: the Tenant Function App and what it needs.</summary>
        /// <param name="configuration">The logic area view; <c>Functions:App</c> binds the Function App options.</param>
        public static IServiceCollection AddFunctionsServices(
            this IServiceCollection services, IConfiguration? configuration = null)
        {
            // ISecretService (DECISIONS D6): the in-process secret resolver reads the secret store.
            services.AddBlocksSecrets();

            // The secret names a tenant may allow for its functions (FunctionAppConfigService).
            services.AddSingleton<ISecretResolver>(sp => FunctionSecretResolverChoice.Create(sp, sp.GetRequiredService<IConfiguration>()));
            services.AddHttpClient(nameof(BlocksOsHttpSecretResolver));

            // The Tenant Function App: the only function runtime.
            services.AddFunctionAppServices(configuration);
            return services;
        }

        /// <summary>Worker only: the Action trigger (puts received actions in the tenant inbox).</summary>
        public static IServiceCollection AddFunctionsWorkerServices(this IServiceCollection services)
        {
            services.AddSingleton<IFunctionActionTriggerService, FunctionAppActionTrigger>();
            return services;
        }

    }
}
