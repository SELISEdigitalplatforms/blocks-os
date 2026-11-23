using Blocks.DataAccess;
using Blocks.Genesis;
using Blocks.Genesis.Notifications;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Blocks.Notifications;
using Blocks.Secrets;
using Proxy.DomainService;
using Scheduler.DomainService.Utils;

namespace Scheduler.Worker;

/// <summary>
/// The scheduler worker's share of a worker process: Hangfire on shared Mongo storage (database
/// <c>blocks_logic_scheduler</c>), the schedule registry consumers and the startup reseed. Safe with several replicas
/// (design §9.2): Hangfire's distributed locks make one replica enqueue each occurrence and one worker run it, and
/// every apply takes a per-schedule Redis lock. The scheduler code lives in Scheduler.DomainService.
/// </summary>
public sealed class SchedulerWorkerPart : IWorkerPart
{
    public string Module => "scheduler";

    public string Area => Areas.Logic;

    /// <summary>The old worker's queue, verbatim: <c>blcoks_logic_scheduler_job_registry_listener</c>, one at a time.</summary>
    public MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return SchedulerConstants.GetSchedulerMessageConfiguration(secret.MessageConnectionString);
    }

    /// <summary>None: the registry queue is the one queue, consumed by the schedule upsert and delete consumers.</summary>
    public IReadOnlySet<string> DeclareOnlyQueues { get; } = new HashSet<string>(StringComparer.Ordinal);

    public void AddServices(IServiceCollection services, IConfiguration areaConfiguration, IBlocksSecret secret)
    {
        services.AddBlocksDataAccessOnce();
        // The one built-in notification sender (os, data and logic forms); it publishes through Genesis.
        services.AddBuiltInNotificationSender();
        services.AddBlocksNotifications();
        services.AddSchedulerServices();
        // {{$VAR.name}} in webhook headers / payload is resolved at fire time: the scoped ISecretService
        // (AddBlocksSecrets) behind the resolver Proxy and Workflow already use.
        services.AddBlocksSecrets();
        services.AddProxyVariableResolver();
        // Hangfire's storage lives on the root cluster, in its own database.
        services.AddSchedulerWorkerServices(secret.DatabaseConnectionString);
    }
}
