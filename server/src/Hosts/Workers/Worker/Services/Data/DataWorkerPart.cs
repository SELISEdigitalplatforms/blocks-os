using DataGateway.DomainService.Migration;
using Blocks.Genesis;
using Blocks.Hosting.Background;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Data.Worker.Consumers.Schemas;
using Data.Worker.Jobs;
using DataGateway.DomainService;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Services;
using DataGateway.Rest;
using Storage.DomainService.Storage;
using Storage.DomainService.Utilities;
using Worker.Services;

namespace Data.Worker;

/// <summary>
/// The data worker's share of a worker process: the schema export and import consumers, the data import consumer and
/// the default-directory consumer, and the two off-by-default migration jobs. <c>MigrationCompletionEvent</c> is not consumed: the old worker
/// registered a consumer for it but bound neither queue it is sent on, so it never ran (the os worker owns that message).
/// </summary>
public sealed class DataWorkerPart : IWorkerPart
{
    private readonly ICloudBuildSecret? _cloudBuildSecret;

    /// <param name="cloudBuildSecret">
    /// Read from the vault at startup; tests pass none (an empty instance the services never read).
    /// </param>
    public DataWorkerPart(ICloudBuildSecret? cloudBuildSecret = null)
    {
        _cloudBuildSecret = cloudBuildSecret;
    }

    public string Module => "data";

    public string Area => Areas.Data;

    public MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        GraphQlConstant.GetMessageConfiguration(secret.MessageConnectionString);

    /// <summary>
    /// None. The storage queue carries <c>CreateDefaultFolderEvent</c> from Configuration while this part's consumer is
    /// for <c>CreateDefaultDirectoryEvent</c>: the old worker bound it anyway, so it is treated as consumed.
    /// </summary>
    public IReadOnlySet<string> DeclareOnlyQueues { get; } = new HashSet<string>(StringComparer.Ordinal);

    public void AddServices(IServiceCollection services, IConfiguration areaConfiguration, IBlocksSecret secret)
    {
        services.AddHttpClient();
        services.AddVerioSystemSettings();

        services.AddHostedService<PeriodicPingBackgroundService>();

        // DSC secret migration job (data SPEC1 §3.6): off unless DataSourceSecretMigration__Mode is set.
        services.AddSingleton<IDscMigrationDatabases, DscMigrationDatabases>();
        services.AddSingleton<IDscMigrationRedis, DscMigrationRedis>();
        services.AddHostedService<DataSourceSecretMigrationJob>();

        // Storage-config migration job (StorageConfigurations to KeyValueStores + SecretStore): off unless
        // StorageConfigMigration__Mode is set. Same lock/tenant infrastructure as the DSC job.
        services.AddSingleton<IStorageConfigMigrationDatabases, StorageConfigMigrationDatabases>();
        services.AddSingleton<StorageConfigMigrationVerifier>();
        services.AddSingleton<StorageConfigMigrationTargets>();
        services.AddHostedService<StorageConfigMigrationJob>();

        // Schema export and import: at most Worker:HeavyJobs:<kind>:Max of each at once in this process (design §1).
        services.AddHeavySchemaConsumers();
        services.AddSingleton<IConsumer<CreateDefaultDirectoryEvent>, CreateDefaultDirectoryEventConsumer>();
        // Read from the vault by Main (tests build the host without a vault: an empty instance).
        services.AddSingleton(_cloudBuildSecret ?? new CloudBuildSecret());
        services.AddStorageDomainServices();
        services.RegisterSchemaServices();
        // The data import job (#385): the gateway engine, its transactions and after-write queue (a hosted service), the
        // entity models and the REST limits. The published-schema stores are added once (TryAdd in both registrations).
        services.RegisterGatewayServices();
        services.AddDataGatewayRest(areaConfiguration);
        // Environment migration: the schemas step runs as a transfer job on this part's import/export queue.
        services.AddTransferJobs<DataWorkerPart>(areaConfiguration);
        services.AddSchemaMigrationStep();
    }
}
