using System.Text.Json.Nodes;
using Blocks.DataTransfer.Contracts;

namespace Blocks.DataTransfer.Migration;

/// <summary>
/// Moves one feature from a source environment to a target: a review that only counts, and an apply. Every import/export
/// area gets one without code (<see cref="AreaMigrationStep"/>); a feature with its own import (schemas, functions, ...)
/// registers its own with <see cref="TransferMigrationServiceCollectionExtensions.AddTransferMigrationStep{TStep}"/>.
/// Run each part in its environment with <see cref="ITransferMigrationPlaces"/>; never delete in the target.
/// </summary>
public interface ITransferMigrationStep
{
    string Area { get; }

    /// <summary>The job queue of the worker part that runs this step.</summary>
    string Queue { get; }

    Task<TransferMigrationReview> ReviewAsync(TransferMigrationRun run, CancellationToken ct);

    Task<ImportResult> ApplyAsync(TransferMigrationRun run, CancellationToken ct);
}

/// <summary>
/// Reads an area's secrets in the source for a migration with "Copy secrets" on; they are written to the target as typed
/// secrets are on import (encrypted until the job uses them). Register with
/// <see cref="TransferMigrationServiceCollectionExtensions.AddTransferSecretReader{TReader}"/>.
/// </summary>
public interface ITransferSecretReader
{
    string Area { get; }

    /// <summary>For each exported item, in order, its secret values by <c>SecretFields</c> path; an empty map when it has none.</summary>
    Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> ReadAsync(IReadOnlyList<JsonObject> items, CancellationToken ct);

    /// <summary>Whether a new item can't be created without a secret.</summary>
    bool NeedsSecretToCreate(JsonObject item);
}
