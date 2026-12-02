using Blocks.Secrets;
using Functions.DomainService.Repositories;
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
            // ISecretService (DECISIONS D6): the tenant login passwords live in the secret store.
            services.AddBlocksSecrets();

            // The old function stores, read only by the one-time move into the workspace (TenantApp/Migration).
            services.AddSingleton<IFunctionRepository, FunctionRepository>();
            services.AddSingleton<IFunctionEventSettingsRepository, FunctionEventSettingsRepository>();

            // ctx.secrets.get of the pods (FunctionRuntimeService).
            services.AddSingleton<ISecretResolver>(sp => SelectSecretResolver(sp));
            services.AddHttpClient(nameof(BlocksOsHttpSecretResolver));

            // The Tenant Function App: the only function runtime.
            services.AddFunctionAppServices(configuration);
            return services;
        }

        /// <summary>Worker only: the Action trigger, which puts received actions in the tenant inbox.</summary>
        public static IServiceCollection AddFunctionsWorkerServices(this IServiceCollection services)
        {
            services.AddSingleton<IFunctionActionTriggerService, FunctionAppActionTrigger>();
            return services;
        }

        private static ISecretResolver SelectSecretResolver(IServiceProvider sp)
        {
            var configuration = sp.GetRequiredService<IConfiguration>();
            var resolverName = configuration["Functions:SecretResolver"];

            // Defaults to the HTTP fallback rather than the in-process SDK: the in-process
            // resolver's only value store is Azure Key Vault (DECISIONS.md open question #3),
            // which is not confirmed for every environment this runs in, whereas the HTTP path
            // degrades to a clear, attributable per-call failure instead of every secret
            // resolution throwing at startup.
            return string.Equals(resolverName, "nuget", StringComparison.OrdinalIgnoreCase)
                ? ActivatorUtilities.CreateInstance<NugetSecretResolver>(sp)
                : ActivatorUtilities.CreateInstance<BlocksOsHttpSecretResolver>(sp);
        }
    }
}
