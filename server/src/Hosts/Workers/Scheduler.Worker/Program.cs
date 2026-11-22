using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;

namespace Scheduler.Worker;

/// <summary>
/// blocks-logic-scheduler-worker: Hangfire on shared Mongo storage (database <c>blocks_logic_scheduler</c>), the
/// schedule registry consumers and the startup reseed. Safe with several replicas (design §9.2): Hangfire's
/// distributed locks make one replica enqueue each occurrence and one worker run it, and every apply takes a
/// per-schedule Redis lock. The scheduler code lives in Scheduler.DomainService.
/// </summary>
public sealed class Program : IWorkerHost
{
    /// <summary>Unchanged from the old scheduler worker: logs and health-ping rows keep their name.</summary>
    public static string ServiceName => "blocks-logic-scheduler-worker";

    public static async Task Main(string[] args)
    {
        var vaultType = ApplicationConfigurations.ResolveVaultType();
        var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(ServiceName, vaultType);

        await CreateHostBuilder(args, secret).Build().RunAsync();
    }

    private static readonly SchedulerWorkerPart Part = new();

    /// <summary>The old worker's queue, verbatim: <c>blcoks_logic_scheduler_job_registry_listener</c>, one at a time.</summary>
    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        Part.CreateMessageConfiguration(secret);

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) => builder.AddServiceSecretDocument(secret, Areas.Logic))
            .ConfigureServices((context, services) =>
            {
                Part.AddServices(services, context.Configuration, secret);

                // Last: Genesis builds its routing table from the services registered so far.
                (workerSetup ?? ApplicationConfigurations.ConfigureWorker)(services, Part.CreateMessageConfiguration(secret));
            });
}
