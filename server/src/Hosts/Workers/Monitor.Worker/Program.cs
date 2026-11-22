using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Monitor.DomainService.Shared.Utilities;

namespace Monitor.Worker;

/// <summary>
/// blocks-monitor-worker: the outbound monitor scheduler and the heartbeat (inbound ping) checker, run by one replica
/// at a time under a Redis leader lease (<see cref="MonitorLeaderService"/>, design §9.2), and the config-update consumer.
/// </summary>
public sealed class Program : IWorkerHost
{
    /// <summary>Unchanged from the old monitor worker: logs and health-ping rows keep their name.</summary>
    public static string ServiceName => "blocks-monitor-worker";

    public static async Task Main(string[] args)
    {
        var vaultType = ApplicationConfigurations.ResolveVaultType();
        var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(ServiceName, vaultType);

        await CreateHostBuilder(args, secret).Build().RunAsync();
    }

    private static readonly MonitorWorkerPart Part = new();

    /// <summary>The old worker's queue, verbatim: <c>blocks_alert_monitor_config_update_listener</c>.</summary>
    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        Part.CreateMessageConfiguration(secret);

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) => builder.AddServiceSecretDocument(secret, Areas.Monitor))
            .ConfigureServices((context, services) =>
            {
                Part.AddServices(services, context.Configuration, secret);

                (workerSetup ?? ApplicationConfigurations.ConfigureWorker)(services, Part.CreateMessageConfiguration(secret));
            });
}
