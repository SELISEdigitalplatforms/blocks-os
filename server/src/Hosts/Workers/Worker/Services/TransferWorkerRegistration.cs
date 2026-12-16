using Blocks.DataAccess;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Jobs;
using Blocks.Extension.DependencyInjection;
using Blocks.Genesis.Notifications;
using Blocks.Hosting.Workers;
using Blocks.Notifications;
using Blocks.Secrets;
using Storage.DomainService.Utilities;

namespace Worker.Services;

/// <summary>
/// The transfer jobs of a worker part other than logic (story #258): the shared helper and jobs, what the job runner
/// uses (Storage, the built-in notification sender, secrets) and one gated consumer of the part's own job queue
/// (<c>Worker:HeavyJobs:DataTransfer:Max</c>, default 2). The part binds the queue in its message configuration and
/// registers its areas.
/// </summary>
public static class TransferWorkerRegistration
{
    public static IServiceCollection AddTransferJobs<TPart>(this IServiceCollection services, IConfiguration areaConfiguration)
        where TPart : IWorkerPart
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(areaConfiguration);
        services.AddBlocksSecrets();
        services.AddDataTransfer(areaConfiguration);
        services.AddDataTransferJobs();
        services.AddBlocksDataAccessOnce();
        services.AddBuiltInNotificationSender();
        services.AddBlocksNotifications();
        services.AddStorageDomainServices();
        services.RegisterBlocksStorageServices();
        services.AddGatedConsumer<DataTransferJobMessage, TransferJobConsumer<TPart>>(DataTransferQueues.GateKind);
        return services;
    }
}
