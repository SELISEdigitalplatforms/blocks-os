using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Services;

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
        new DataWorkerPart().CreateMessageConfiguration(secret);

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        Build(args, secret, workerSetup, cloudBuildSecret: null);

    private static IHostBuilder Build(
        string[] args,
        IBlocksSecret secret,
        Action<IServiceCollection, MessageConfiguration>? workerSetup,
        ICloudBuildSecret? cloudBuildSecret)
    {
        var part = new DataWorkerPart(cloudBuildSecret);
        return Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) =>
            {
                ApplicationConfigurations.ConfigureWorkerEnv(builder, args);
                builder.AddServiceSecretDocument(secret, Areas.Data);
            })
            .ConfigureServices((context, services) =>
            {
                part.AddServices(services, context.Configuration, secret);

                (workerSetup ?? ApplicationConfigurations.ConfigureWorker)(services, part.CreateMessageConfiguration(secret));
            });
    }
}
