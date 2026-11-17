using Microsoft.Extensions.DependencyInjection;

namespace Blocks.Secrets.Catalog
{
    internal static class SecretCatalogServiceCollectionExtensions
    {
        /// <summary>
        /// Read-only catalog of the tenant's platform secrets, shared by every module that offers a secret picker
        /// (Proxy, Workflow, ...). ISecretService is scoped (AddBlocksSecrets), so this wrapper is scoped too: a
        /// singleton would fail Development's ValidateScopes check at host build.
        /// </summary>
        internal static IServiceCollection AddSecretCatalog(this IServiceCollection services) =>
            services.AddScoped<ISecretCatalogService, SecretCatalogService>();
    }
}
