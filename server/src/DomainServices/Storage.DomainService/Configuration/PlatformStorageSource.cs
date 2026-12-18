using Blocks.Genesis;
using Microsoft.Extensions.Configuration;

namespace DomainService.Configuration
{
    /// <summary>
    /// Where the platform storage configurations live: the root tenant's rows in the root database, with their secrets
    /// in the root tenant. A project's platform-managed row (<see cref="StorageSettings.IsPlatformManaged"/>) is
    /// resolved against these.
    /// </summary>
    public interface IPlatformStorageSource
    {
        /// <summary>The root tenant id from configuration <c>RootTenantId</c>; null when it is not configured.</summary>
        string? RootTenantId { get; }

        /// <summary>The root tenant's scope (root database, root tenant secrets); null when no root tenant is configured.</summary>
        StorageConfigScope? RootScope();
    }

    public sealed class PlatformStorageSource : IPlatformStorageSource
    {
        public const string RootTenantIdKey = "RootTenantId";

        private readonly IConfiguration _configuration;
        private readonly IBlocksSecret _blocksSecret;
        private readonly IDbContextProvider _dbContextProvider;

        public PlatformStorageSource(IConfiguration configuration, IBlocksSecret blocksSecret, IDbContextProvider dbContextProvider)
        {
            _configuration = configuration;
            _blocksSecret = blocksSecret;
            _dbContextProvider = dbContextProvider;
        }

        public string? RootTenantId
        {
            get
            {
                var value = _configuration[RootTenantIdKey];
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
        }

        public StorageConfigScope? RootScope()
        {
            var rootTenantId = RootTenantId;
            return rootTenantId is null
                ? null
                : StorageConfigScope.ForDatabase(
                    rootTenantId,
                    _dbContextProvider.GetDatabase(_blocksSecret.DatabaseConnectionString, _blocksSecret.RootDatabaseName));
        }
    }
}
