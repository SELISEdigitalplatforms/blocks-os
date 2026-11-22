using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Logic.Worker.Consumers.Actions;
using Logic.Worker.Consumers.Workflow;
using Scheduler.DomainService.Models;

namespace Logic.Worker;

/// <summary>
/// blocks-logic-worker: workflow node execution (17 node queues) and the workflow triggers (email, data, action, schedule,
/// error), workflow import, queued mail and mail status, mobile push, and the Functions result, retry and sweep services.
/// The registrations are the old logic worker's (import/blocks-logic/server/Worker at the cut-off), moved onto the merged
/// domain services: logic's Identifier and DataAccess copies are os's Identifier and Blocks.DataAccess now (Task 19).
/// </summary>
public sealed class Program : IWorkerHost
{
    /// <summary>Unchanged from the old logic worker: logs, traces and health-ping rows keep their name.</summary>
    public static string ServiceName => "blocks-logic-worker";

    public static async Task Main(string[] args)
    {
        var vaultType = ApplicationConfigurations.ResolveVaultType();
        var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(ServiceName, vaultType);

        await CreateHostBuilder(args, secret).Build().RunAsync();
    }

    private static readonly LogicWorkerPart Part = new();

    /// <summary>
    /// The old worker's queues and topic, verbatim, with their prefetch and parallel settings: everything logic's Api and
    /// MailBoxSyncService send except the schedule registry queue, which Scheduler.Worker consumes.
    /// </summary>
    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        Part.CreateMessageConfiguration(secret);

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) => builder.AddServiceSecretDocument(secret, Areas.Logic))
            .ConfigureServices((context, services) =>
            {
                Part.AddServices(services, context.Configuration, secret);
                // BlocksAction and PublishScheduleCommand are shared types: here the logic handlers take them.
                services.AddSingleton<IConsumer<BlocksAction>, BlocksActionConsumer>();
                services.AddSingleton<IConsumer<PublishScheduleCommand>, SchedulerTriggerConsumer>();

                (workerSetup ?? ApplicationConfigurations.ConfigureWorker)(services, Part.CreateMessageConfiguration(secret));
            });
}
