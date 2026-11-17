using Blocks.Extension.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Storage.DomainService.Certificates
{
    internal static class CertificateStorageServiceCollectionExtensions
    {
        /// <summary>The service behind logic's <c>Certificate/Upload</c>. It reads the tenant's <c>Default</c> storage configuration, so that is registered too. Idempotent.</summary>
        internal static IServiceCollection AddCertificateStorage(this IServiceCollection services)
        {
            services.AddBlocksStorageConfiguration();
            services.TryAddSingleton<ICertificateStorageService, CertificateStorageService>();
            return services;
        }
    }
}
