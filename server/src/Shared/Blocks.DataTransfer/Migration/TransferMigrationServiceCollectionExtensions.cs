using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Blocks.DataTransfer.Migration;

public static class TransferMigrationServiceCollectionExtensions
{
    /// <summary>
    /// Registers environment migration: the review and start service, the step job runner, the record store and the
    /// step finder. Called by <c>AddDataTransferJobs</c>, so every host that runs transfer jobs can run a step.
    /// </summary>
    public static IServiceCollection AddTransferMigration(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ITransferMigrationPlaces, TransferMigrationPlaces>();
        services.TryAddScoped<ITransferMigrationStore, TransferMigrationStore>();
        services.TryAddScoped<TransferMigrationSteps>();
        services.TryAddScoped<ITransferMigrationService, TransferMigrationService>();
        services.TryAddScoped<TransferMigrationJobRunner>();
        return services;
    }

    /// <summary>Registers a feature's own migration step (scoped), used instead of its import/export area's.</summary>
    public static IServiceCollection AddTransferMigrationStep<TStep>(this IServiceCollection services)
        where TStep : class, ITransferMigrationStep
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITransferMigrationStep, TStep>());
        return services;
    }

    /// <summary>Registers how an area's secrets are read for "Copy secrets" (scoped).</summary>
    public static IServiceCollection AddTransferSecretReader<TReader>(this IServiceCollection services)
        where TReader : class, ITransferSecretReader
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITransferSecretReader, TReader>());
        return services;
    }
}
