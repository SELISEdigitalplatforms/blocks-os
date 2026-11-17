using Blocks.Genesis;
using Blocks.Hosting.Background;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Data.Worker.Consumers.Schemas;
using Data.Worker.Jobs;
using DataGateway.DomainService;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Services;
using Storage.DomainService.Storage;
using Storage.DomainService.Utilities;

namespace Data.Worker;

/// <summary>
/// blocks-data-worker: the schema export and import consumers and the default-directory consumer, and the two
/// off-by-default migration jobs. <c>MigrationCompletionEvent</c> is not consumed: the old worker registered a
/// consumer for it but bound neither queue it is sent on, so it never ran (the os worker owns that message).
/// </summary>
public sealed class Program : IWorkerHost
{
    /// <summary>Unchanged from the old data worker: logs and health-ping rows keep their name.</summary>
    public static string ServiceName => GraphQlConstant.WorkerServiceName;

    public static async Task Main(string[] args)
    {
        var vaultType = ApplicationConfigurations.ResolveVaultType();
        var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(ServiceName, vaultType);
        // Genesis has set up its Serilog logger above; missing vault values are reported there by name.
        using var startupLogs = new Serilog.Extensions.Logging.SerilogLoggerFactory();
        var cloudBuildSecret = await DataGateway.DomainService.Entities.CloudBuildSecret.ProcessBlocksSecret(
            vaultType, startupLogs.CreateLogger(typeof(DataGateway.DomainService.Entities.CloudBuildSecret).FullName!));

        await Build(args, secret, workerSetup: null, cloudBuildSecret).Build().RunAsync();
    }

    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        GraphQlConstant.GetMessageConfiguration(secret.MessageConnectionString);

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        Build(args, secret, workerSetup, cloudBuildSecret: null);

    private static IHostBuilder Build(
        string[] args,
        IBlocksSecret secret,
        Action<IServiceCollection, MessageConfiguration>? workerSetup,
        ICloudBuildSecret? cloudBuildSecret) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) =>
            {
                ApplicationConfigurations.ConfigureWorkerEnv(builder, args);
                builder.AddServiceSecretDocument(secret, Areas.Data);
            })
            .ConfigureServices(services =>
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

                services.AddSingleton<IConsumer<SchemaExportEvent>, SchemaExportEventConsumer>();
                services.AddSingleton<IConsumer<SchemaImportEvent>, SchemaImportEventConsumer>();
                services.AddSingleton<IConsumer<CreateDefaultDirectoryEvent>, CreateDefaultDirectoryEventConsumer>();
                // Read from the vault by Main (tests build the host without a vault: an empty instance).
                services.AddSingleton(cloudBuildSecret ?? new DataGateway.DomainService.Entities.CloudBuildSecret());
                services.AddStorageDomainServices();
                services.RegisterSchemaServices();

                (workerSetup ?? ApplicationConfigurations.ConfigureWorker)(services, CreateMessageConfiguration(secret));
            });
}
