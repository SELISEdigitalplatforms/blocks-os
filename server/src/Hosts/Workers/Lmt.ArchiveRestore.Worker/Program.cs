using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Blocks.Lmt.Repositories.ColdRestore;
using Blocks.Lmt.Utilities;
using Lmt.ArchiveRestore.Worker.Consumers;

namespace Lmt.ArchiveRestore.Worker;

/// <summary>blocks-os-lmt-cold-archive-restore-worker: LMT backup, cleanup, hydration check and restore queues.</summary>
public sealed class Program : IWorkerHost
{
    public static string ServiceName => "blocks-os-lmt-cold-archive-restore-worker";

    public static async Task Main(string[] args)
    {
        var vaultType = ApplicationConfigurations.ResolveVaultType();
        var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(ServiceName, vaultType);

        var host = CreateHostBuilder(args, secret).Build();

        // Restore queries are indexed here rather than lazily, so the first status poll after a deploy is
        // already fast. EnsureIndexesAsync swallows its own failures: startup must not depend on it.
        await host.Services.GetRequiredService<IRestoreIndexInitializer>().EnsureIndexesAsync();

        await host.RunAsync();
    }

    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        Constants.GetMessageConfiguration(secret.MessageConnectionString);

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) => builder.AddServiceSecretDocument(secret, Areas.Os))
            .ConfigureServices(services =>
            {
                services.AddHttpClient();
                services.AddCloudLmtServices();
                services.AddLmtConsumers();
                (workerSetup ?? ApplicationConfigurations.ConfigureWorker)(services, CreateMessageConfiguration(secret));
            });
}
