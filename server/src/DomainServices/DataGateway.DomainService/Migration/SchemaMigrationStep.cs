using System.Globalization;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Migration;
using Blocks.Genesis;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Models.Import;
using DataGateway.DomainService.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DataGateway.DomainService.Migration;

/// <summary>
/// The schemas step of an environment migration: the schema export of every schema (with policies, validation rules
/// and indexes) runs in the source, then the schema import's own analysis and reviewed import in the target. New
/// schemas are created, changed ones updated only when the switch is on. Nothing is deleted in the target: the import
/// runs with <see cref="SchemaImportEvent.NeverDelete"/>. Records are not moved.
/// </summary>
public sealed class SchemaMigrationStep(ITransferMigrationPlaces places) : ITransferMigrationStep
{
    public const string AreaName = "schemas";

    public string Area => AreaName;

    /// <summary>The data worker part's queue.</summary>
    public string Queue => GraphQlConstant.DataGatewayQueueName;

    public async Task<TransferMigrationReview> ReviewAsync(TransferMigrationRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var bytes = await ExportSourceAsync(run).ConfigureAwait(false);
        return await places.InAsync(run.TargetTenantId, async sp =>
        {
            var plan = await PlanAsync(sp, bytes, run, ct).ConfigureAwait(false);
            return new TransferMigrationReview
            {
                Area = AreaName,
                New = plan.Selected.Count(r => r.Stored is null),
                Update = plan.Selected.Count(r => r.Stored is not null),
                Unchanged = plan.Analysis.Rows.Count - plan.Selected.Count - plan.Blocked.Count,
                Blocked = plan.Blocked.Count,
                Issues = [.. plan.Blocked.Values],
            };
        }).ConfigureAwait(false);
    }

    public async Task<ImportResult> ApplyAsync(TransferMigrationRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var bytes = await ExportSourceAsync(run).ConfigureAwait(false);
        return await places.InAsync(run.TargetTenantId, async sp =>
        {
            var plan = await PlanAsync(sp, bytes, run, ct).ConfigureAwait(false);
            var result = new SchemaImportResult();
            if (plan.Selected.Count > 0)
            {
                var context = BlocksContext.GetContext();
                result = await sp.GetRequiredService<ISchemaImportService>().ImportAsync(new SchemaImportEvent
                {
                    FileId = run.JobId,
                    ProjectKey = run.TargetTenantId,
                    CallerUserId = context?.UserId ?? string.Empty,
                    CallerTenantId = context?.OriginalTenantId ?? string.Empty,
                    CallerOrganizationId = context?.OrganizationId ?? string.Empty,
                    ContentHash = plan.File.ContentHash,
                    NeverDelete = true,
                    // As the console's apply check builds them: what the job checks against is this analysis.
                    Items = plan.Selected.Select(r => new SchemaImportEventItem
                    {
                        SchemaName = r.SchemaName,
                        ExpectedFingerprint = r.CurrentFingerprint,
                        ExpectedParts = new SchemaImportPartHashes
                        {
                            Schema = r.Current.Schema,
                            Policies = r.Current.Policies,
                            Validations = r.Current.Validations,
                            Indexes = r.Current.Indexes,
                        },
                        UniqueIndexOps = r.UniqueIndexOps.ToList(),
                    }).ToList(),
                }, bytes).ConfigureAwait(false);
            }

            return ImportResult.From(AreaName, Rows(plan, result));
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether importing the row without deleting changes the target. A removed policy or index, or the removed rules
    /// of a field the file does not have, are kept, so they are not a change here.
    /// </summary>
    internal static bool WritesSomething(SchemaImportAnalysisRow row) =>
        row.Changes.Any(c => c.Kind != SchemaImportChangeKind.Removed || !IsKept(row, c.Field));

    private static bool IsKept(SchemaImportAnalysisRow row, string field)
    {
        if (field.StartsWith("policy:", StringComparison.Ordinal) || field.StartsWith("index:", StringComparison.Ordinal))
            return true;
        if (!field.StartsWith("validation:", StringComparison.Ordinal))
            return false;
        // validation:<field>:<rule type>
        var key = field["validation:".Length..];
        var end = key.LastIndexOf(':');
        return !row.IncomingValidations.ContainsKey(end < 0 ? key : key[..end]);
    }

    private sealed record Plan(
        SchemaExportFile File,
        SchemaImportAnalysis Analysis,
        List<SchemaImportAnalysisRow> Selected,
        Dictionary<SchemaImportAnalysisRow, TransferMigrationIssue> Blocked);

    /// <summary>Every schema of the source, with policies, validation rules and indexes.</summary>
    private Task<byte[]> ExportSourceAsync(TransferMigrationRun run) =>
        places.InAsync(run.SourceTenantId, async sp =>
        {
            var (bytes, _) = await sp.GetRequiredService<ISchemaExportService>().BuildExportBytesAsync(new SchemaExportEvent
            {
                FileId = run.JobId,
                ProjectKey = run.SourceTenantId,
                ExportOption = SchemaExportOption.All,
            }).ConfigureAwait(false);
            return bytes;
        });

    /// <summary>
    /// The import's analysis in the target, and the rows chosen: new ones, and changed ones when the switch is on.
    /// The chosen schemas must still be valid on their own (a reference to one left out resolves to the target's).
    /// </summary>
    private static async Task<Plan> PlanAsync(IServiceProvider sp, byte[] bytes, TransferMigrationRun run, CancellationToken ct)
    {
        // The import's own limit (it refuses a larger file).
        if (bytes.Length > SchemaImportFileReader.MaxFileBytes)
            throw new DataTransferException(DataTransferCodes.FileTooLarge, 413);

        var file = SchemaExchangeCodec.Read(bytes);
        SchemaImportAnalyzer.Prepare(file);
        var analyzer = sp.GetRequiredService<SchemaImportAnalyzer>();
        var analysis = await analyzer.AnalyzeAsync(file, run.TargetTenantId, runDuplicateChecks: false, ct).ConfigureAwait(false);

        var blocked = analysis.Rows.Where(r => r.IsBlocked).ToDictionary(r => r, r => Issue(r.SchemaName, r.ReasonCode));
        var selected = analysis.Rows
            .Where(r => r.Status == SchemaImportStatus.New
                || (run.UpdateExisting && r.Status == SchemaImportStatus.Changed && WritesSomething(r)))
            .ToList();

        while (selected.Count > 0 && selected.Count < analysis.Rows.Count)
        {
            var errors = await analyzer.ValidateDocumentsAsync(selected.Select(r => r.Document).ToList(), run.TargetTenantId).ConfigureAwait(false);
            var invalid = selected.Where((_, i) => errors[i].Count > 0).ToList();
            if (invalid.Count == 0)
                break;
            foreach (var row in invalid)
            {
                selected.Remove(row);
                blocked[row] = Issue(row.SchemaName, SchemaImportReasonCode.Invalid);
            }
        }

        return new Plan(file, analysis, selected, blocked);
    }

    private static TransferMigrationIssue Issue(string name, string? reasonCode) => new()
    {
        Name = name,
        Code = reasonCode switch
        {
            SchemaImportReasonCode.AmbiguousMatch => DataTransferCodes.AmbiguousMatch,
            SchemaImportReasonCode.DuplicateInFile => DataTransferCodes.DuplicateInFile,
            _ => DataTransferCodes.InvalidItem,
        },
        Values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal) { ["reason"] = reasonCode },
    };

    /// <summary>One row per schema of the source, in file order, then one failed row per index the import could not create.</summary>
    private static List<ImportResultRow> Rows(Plan plan, SchemaImportResult result)
    {
        var rows = new List<ImportResultRow>();
        foreach (var row in plan.Analysis.Rows)
        {
            var outcome = new ImportResultRow
            {
                Key = row.Index.ToString(CultureInfo.InvariantCulture),
                Name = row.SchemaName,
                Outcome = ImportResultRow.OutcomeSkipped,
                ReasonCode = DataTransferCodes.SkippedByUser,
            };
            if (plan.Blocked.TryGetValue(row, out var issue))
            {
                outcome.ReasonCode = issue.Code;
                outcome.Values = issue.Values;
            }
            else if (result.Created.Contains(row.SchemaName))
            {
                outcome.Outcome = ImportResultRow.OutcomeCreated;
                outcome.ReasonCode = null;
            }
            else if (result.Updated.Contains(row.SchemaName))
            {
                outcome.Outcome = ImportResultRow.OutcomeUpdated;
                outcome.ReasonCode = null;
            }
            else if (result.Skipped.FirstOrDefault(s => s.SchemaName == row.SchemaName) is { } skipped)
            {
                outcome.ReasonCode = skipped.Reason == SchemaImportResult.ChangedAfterPreview ? DataTransferCodes.ChangedAfterPreview : DataTransferCodes.InvalidItem;
                outcome.Values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal) { ["reason"] = skipped.Reason };
            }

            rows.Add(outcome);
        }

        rows.AddRange(result.FailedIndexes.Select(f => new ImportResultRow
        {
            Key = $"{f.SchemaName}:{f.IndexName}",
            Name = f.SchemaName,
            Outcome = ImportResultRow.OutcomeFailed,
            ReasonCode = DataTransferCodes.CreateFailed,
            Values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal) { ["index"] = f.IndexName, ["reason"] = f.Reason },
        }));
        return rows;
    }
}

public static class SchemaMigrationServiceCollectionExtensions
{
    /// <summary>Registers the schemas step of an environment migration (needs the schema services and <c>AddTransferMigration</c>).</summary>
    public static IServiceCollection AddSchemaMigrationStep(this IServiceCollection services) =>
        services.AddTransferMigrationStep<SchemaMigrationStep>();
}
