using Blocks.Extension.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace Blocks.Extensions.DependencyInjection
{
    public static class DriverServiceExtension
    {
        /// <summary>
        /// Registers every part of the driver package. One call per part, so a part is added with one line:
        /// Storage here; Localization and Monitor are added by their own tasks.
        /// </summary>
        public static IServiceCollection RegisterBlocksDriverServices(this IServiceCollection services)
        {
            services.RegisterBlocksStorageServices();
            services.RegisterBlocksObservabilityServices();
            return services;
        }
    }
}
