using Blocks.Genesis;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Blocks.Lmt.Repositories.ColdRestore;
using Blocks.Lmt.Utilities;
using Lmt.ArchiveRestore.Worker.Consumers;

namespace Lmt.ArchiveRestore.Worker;

/// <summary>
/// The lmt archive-restore worker's share of a worker process: LMT backup, cleanup, hydration check and restore queues.
/// It is alone in its host, so it keeps its own <c>IConsumer&lt;PublishScheduleCommand&gt;</c> registration (the maintenance
/// router, inside <c>AddLmtConsumers</c>).
/// </summary>
public sealed class LmtArchiveRestoreWorkerPart : IWorkerPart
{
    public string Module => "lmt-archiverestore";

    public string Area => Areas.Os;

    public MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        Constants.GetMessageConfiguration(secret.MessageConnectionString);

    /// <summary>
    /// None: backup, cold restore, archive restore, cleanup and hydration check each have a consumer
    /// (<c>AddLmtConsumers</c>); the schedule-driven ones reach the maintenance router.
    /// </summary>
    public IReadOnlySet<string> DeclareOnlyQueues { get; } = new HashSet<string>(StringComparer.Ordinal);

    public void AddServices(IServiceCollection services, IConfiguration areaConfiguration, IBlocksSecret secret)
    {
        services.AddHttpClient();
        services.AddCloudLmtServices();
        services.AddLmtConsumers();
    }
}
