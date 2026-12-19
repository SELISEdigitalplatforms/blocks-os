using Microsoft.Extensions.DependencyInjection;
using Blocks.DataTransfer.Migration;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Blocks.DataTransfer.Jobs;

public static class DataTransferJobsServiceCollectionExtensions
{
    /// <summary>
    /// Registers the job store, the start service, the runner and the file store (scoped) and the handler registry
    /// (singleton). Needs Genesis (<c>IDbContextProvider</c>, <c>IMessageClient</c>), the storage domain services, the
    /// built-in notification sender and <c>IHttpClientFactory</c>. Calling it again changes nothing.
    /// </summary>
    public static IServiceCollection AddDataTransferJobs(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHttpClient(TransferFileStore.HttpClientName);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<TransferHandlerRegistry>();
        services.TryAddSingleton<Areas.TransferAreaRegistry>();
        services.TryAddScoped<IDataTransferJobStore, DataTransferJobStore>();
        services.TryAddScoped<IDataTransferJobService, DataTransferJobService>();
        services.TryAddScoped<ITransferFileStore, TransferFileStore>();
        services.TryAddScoped<DataTransferJobRunner>();
        services.AddTransferMigration();
        return services;
    }
}
