using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Blocks.Lmt.Repositories.ColdRestore;
using Lmt.ArchiveRestore.Worker;
using Lmt.ManagedService.Worker;

namespace Lmt.Worker;

/// <summary>
/// blocks-os-net-react-lmt-worker: the LMT managed-service worker (per-service log and trace consumers) and the LMT
/// archive-restore worker (backup, cleanup, hydration check and restore queues) in one process (design §1). Both parts
/// belong to the os area, as the two old workers did, so the secret document is loaded with os's values lifted.
/// </summary>
public sealed class Program : IWorkerHost
{
    /// <summary>One name for the process: logs, the Genesis secrets bootstrap and the health-ping row (design §5).</summary>
    public static string ServiceName => "blocks-os-net-react-lmt-worker";

    public static async Task Main(string[] args)
    {
        var vaultType = ApplicationConfigurations.ResolveVaultType();
        var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(ServiceName, vaultType);

        var host = CreateHostBuilder(args, secret).Build();

        // From the old archive-restore worker: restore queries are indexed here rather than lazily, so the first status
        // poll after a deploy is already fast. EnsureIndexesAsync swallows its own failures: startup must not depend on it.
        await host.Services.GetRequiredService<IRestoreIndexInitializer>().EnsureIndexesAsync();

        await host.RunAsync();
    }

    /// <summary>The two parts, in registration and message-merge order.</summary>
    public static IReadOnlyList<IWorkerPart> Parts { get; } = [new LmtManagedServiceWorkerPart(), new LmtArchiveRestoreWorkerPart()];

    /// <summary>The archive-restore part's queues (the managed-service part binds none): the two parts' configurations merged.</summary>
    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return MessageConfigurationMerger.Merge(
            [.. Parts.Select(p => (p.CreateMessageConfiguration(secret), p.DeclareOnlyQueues))], Parts.Count - 1);
    }

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) => builder.AddServiceSecretDocument(secret, Areas.Os))
            .ConfigureServices((context, services) =>
            {
                foreach (var part in Parts)
                {
                    part.AddServices(services, context.Configuration, secret);
                }

                // Last: Genesis builds its routing table from the services registered so far.
                (workerSetup ?? ApplicationConfigurations.ConfigureWorker)(services, CreateMessageConfiguration(secret));
            });
}
