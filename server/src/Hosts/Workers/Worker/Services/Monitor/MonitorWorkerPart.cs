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
/// The monitor worker's share of a worker process: the outbound monitor scheduler and the heartbeat (inbound ping)
/// checker, run by one replica at a time under a Redis leader lease (<see cref="MonitorLeaderService"/>, design §9.2),
/// and the config-update consumer.
/// </summary>
public sealed class MonitorWorkerPart : IWorkerPart
{
    public string Module => "monitor";

    public string Area => Areas.Monitor;

    /// <summary>The old worker's queue, verbatim: <c>blocks_alert_monitor_config_update_listener</c>.</summary>
    public MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return MonitorConstants.GetWorkerMessageConfiguration(secret.MessageConnectionString);
    }

    /// <summary>None: the one queue is consumed by <see cref="MonitorConfigurationUpdateConsumer"/>.</summary>
    public IReadOnlySet<string> DeclareOnlyQueues { get; } = new HashSet<string>(StringComparer.Ordinal);

    public void AddServices(IServiceCollection services, IConfiguration areaConfiguration, IBlocksSecret secret)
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
    }
}
