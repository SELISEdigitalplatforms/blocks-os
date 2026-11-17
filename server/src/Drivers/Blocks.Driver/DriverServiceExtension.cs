using Blocks.Extension.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace Blocks.Extensions.DependencyInjection
{
    public static class DriverServiceExtension
    {
        /// <summary>
        /// Registers every part of the driver package, one call per part: Storage, Localization (Eurolm) and Monitor
        /// (Observability).
        /// </summary>
        public static IServiceCollection RegisterBlocksDriverServices(this IServiceCollection services)
        {
            services.RegisterBlocksStorageServices();
            services.RegisterBlocksEurolmServices();
            services.RegisterBlocksObservabilityServices();
            return services;
        }
    }
}
