using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Migration;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Localization.Transfer;

/// <summary>
/// Environment migration of the localization modules and keys (area <c>localization-keys</c>): the copy of the
/// environment data migration (<see cref="EnvironmentDataCopier"/>), with "Update existing" as its overwrite switch.
/// Modules by name, then keys by module and key name; nothing is deleted. The repository is given both project keys, so
/// the step runs where it is called.
/// </summary>
public sealed class LocalizationKeysMigrationStep(
    IKeyManagementService keys,
    IEnvironmentDataMigrationRepository repository,
    ILocalizationUniquenessRepository uniqueness,
    ILogger<LocalizationKeysMigrationStep> logger) : ITransferMigrationStep
{
    public const string Name = "localization-keys";

    public string Area => Name;

    public string Queue => Localization.DomainService.Utilities.Constants.DataTransferQueue;

    /// <summary>Modules and keys together: new ones, existing ones updated (switch on) or left (switch off).</summary>
    public async Task<TransferMigrationReview> ReviewAsync(TransferMigrationRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var counts = await Copier().ReviewAsync(run.SourceTenantId, run.TargetTenantId, run.UpdateExisting).ConfigureAwait(false);
        return new TransferMigrationReview
        {
            Area = Name,
            New = counts.Modules.New + counts.Keys.New,
            Update = counts.Modules.Updated + counts.Keys.Updated,
            Unchanged = counts.Modules.Unchanged + counts.Keys.Unchanged,
        };
    }

    /// <summary>Counts only (no row per module or key); skipped are existing rows left and keys that could not be copied.</summary>
    public async Task<ImportResult> ApplyAsync(TransferMigrationRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var counts = await Copier().CopyAsync(run.SourceTenantId, run.TargetTenantId, run.UpdateExisting).ConfigureAwait(false);
        return new ImportResult
        {
            Format = Name,
            Created = counts.Modules.New + counts.Keys.New,
            Updated = counts.Modules.Updated + counts.Keys.Updated,
            Skipped = counts.Modules.Unchanged + counts.Keys.Unchanged + counts.Keys.Skipped,
        };
    }

    private EnvironmentDataCopier Copier() => new(keys, repository, uniqueness, logger);
}

public static class LocalizationKeysMigrationServiceCollectionExtensions
{
    /// <summary>The <c>localization-keys</c> migration step (Api for the review, the localization worker part for the apply).</summary>
    public static IServiceCollection AddLocalizationKeysMigration(this IServiceCollection services) =>
        services.AddTransferMigrationStep<LocalizationKeysMigrationStep>();
}
