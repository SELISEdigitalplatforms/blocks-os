using Functions.DomainService.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Functions.DomainService.Utils
{
    /// <summary>
    /// Which <see cref="ISecretResolver"/> the Api and the Worker use. Logic runs inside the OS process, so the secret
    /// store is in the same process: the in-process <see cref="NugetSecretResolver"/> is the default. The HTTP resolver
    /// is used only when asked for: <c>Functions:SecretResolver</c> = "http", or no choice and
    /// <c>Functions:BlocksOsBaseUrl</c> set (it cannot work without that address).
    /// </summary>
    public static class FunctionSecretResolverChoice
    {
        public const string ResolverKey = "Functions:SecretResolver";
        public const string BaseUrlKey = "Functions:BlocksOsBaseUrl";

        public static bool UseHttp(IConfiguration configuration)
        {
            var name = configuration[ResolverKey];
            if (string.Equals(name, "http", StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrWhiteSpace(name)) return false;
            return !string.IsNullOrWhiteSpace(configuration[BaseUrlKey]);
        }

        public static ISecretResolver Create(IServiceProvider services, IConfiguration configuration)
            => UseHttp(configuration)
                ? ActivatorUtilities.CreateInstance<BlocksOsHttpSecretResolver>(services, configuration)
                : ActivatorUtilities.CreateInstance<NugetSecretResolver>(services);
    }
}
