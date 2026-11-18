using Blocks.Distributed;
using Blocks.Genesis;
using Blocks.Hosting.Background;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Blocks.Secrets;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monitor.DomainService;
using Monitor.DomainService.Health;
using Monitor.DomainService.Shared.Entity;
using Monitor.DomainService.Shared.Utilities;
using Monitor.Worker.Consumers;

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

    /// <summary>The old worker's queue, verbatim: <c>blocks_alert_monitor_config_update_listener</c>.</summary>
    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return MonitorConstants.GetWorkerMessageConfiguration(secret.MessageConnectionString);
    }

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) => builder.AddServiceSecretDocument(secret, Areas.Monitor))
            .ConfigureServices(services =>
            {
                services.AddHttpClient();
                services.AddVerioSystemSettings();

                services.AddHostedService<PeriodicPingBackgroundService>();

                // Heartbeats in Redis, so a ping the Api took is seen here; before AddMonitorServices, whose
                // in-memory store is only a fallback.
                services.TryAddSingleton<IHeartbeatStore, RedisHeartbeatStore>();
                services.AddMonitorServices();
                // Alert mail reads root mail-configuration passwords from Blocks Secrets (blocks-monitor#253).
                services.AddBlocksSecrets();

                // Only the lease holder runs the scheduler and the health-check loop; any replica takes the queue
                // message and signals the leader.
                services.AddBlocksDistributed();
                services.AddHostedService<MonitorLeaderService>();
                services.AddSingleton<IConsumer<MonitorConfigurationUpdateQueue>, MonitorConfigurationUpdateConsumer>();

                (workerSetup ?? ApplicationConfigurations.ConfigureWorker)(services, CreateMessageConfiguration(secret));
            });
}
