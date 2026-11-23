using Blocks.Genesis;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;

namespace Lmt.ManagedService.Worker;

/// <summary>The lmt managed-service worker's share of a worker process: per-service log and trace consumers (no Genesis queue bindings).</summary>
public sealed class LmtManagedServiceWorkerPart : IWorkerPart
{
    public string Module => "lmt-managedservice";

    public string Area => Areas.Os;

    public MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) => new();

    /// <summary>None: the part binds no queue (it subscribes to the per-service log and trace queues itself).</summary>
    public IReadOnlySet<string> DeclareOnlyQueues { get; } = new HashSet<string>(StringComparer.Ordinal);

    public void AddServices(IServiceCollection services, IConfiguration areaConfiguration, IBlocksSecret secret)
    {
        services.AddHttpClient();
        services.AddHostedService<LmtWorker>();
    }
}
