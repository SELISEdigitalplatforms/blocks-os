using System.Reflection;
using Blocks.Extension.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace Blocks.Extensions.DependencyInjection
{
    public static class DriverServiceExtension
    {
        /// <summary>
        /// Registers every part of the driver package. One call per part, so a part is added with one line:
        /// Storage here; Localization (Eurolm.Driver, found beside this assembly) and Monitor are added by their own tasks.
        /// </summary>
        public static IServiceCollection RegisterBlocksDriverServices(this IServiceCollection services)
        {
            services.RegisterBlocksStorageServices();
            RegisterBundledPart(services, "Eurolm.Driver", "Blocks.Extensions.DependencyInjection.EurolmDriverServiceExtension", "RegisterBlocksEurolmServices");
            return services;
        }

        /// <summary>
        /// Calls a part's registration by name. Localization.DomainService needs IStorageDriverService from this assembly, so
        /// this assembly cannot reference Eurolm.Driver (which references Localization.DomainService); the package ships
        /// both side by side in lib/, and the part is loaded from there.
        /// </summary>
        private static void RegisterBundledPart(IServiceCollection services, string assemblyName, string typeName, string methodName)
        {
            var assembly = Assembly.Load(new AssemblyName(assemblyName));
            var method = assembly.GetType(typeName, throwOnError: true)!
                .GetMethod(methodName, BindingFlags.Public | BindingFlags.Static, [typeof(IServiceCollection)])
                ?? throw new InvalidOperationException($"{typeName}.{methodName}(IServiceCollection) not found in {assemblyName}.");
            method.Invoke(null, [services]);
        }
    }
}
