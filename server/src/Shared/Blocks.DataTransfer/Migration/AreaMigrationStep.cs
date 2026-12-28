using System.Globalization;
using System.Text.Json.Nodes;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Blocks.DataTransfer.Migration;

/// <summary>
/// The migration step of an import/export area: the area's own export runs in the source, then its own preview and
/// import job logic in the target, with rows chosen by the group's switches instead of by hand. New rows are created,
/// changed rows updated only when the switch is on, nothing is deleted.
/// </summary>
public sealed class AreaMigrationStep(TransferArea definition, ITransferMigrationPlaces places) : ITransferMigrationStep
{
    /// <summary>Migration files are not uploaded, so the area's upload limit does not apply to reading them.</summary>
    private const long MigrationFileBytes = 512L * 1024 * 1024;

    private readonly string area = definition.Area;

    public string Area => area;

    public string Queue => definition.JobQueue;

    public async Task<TransferMigrationReview> ReviewAsync(TransferMigrationRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var source = await ReadSourceAsync(run, ct).ConfigureAwait(false);
        if (source.Bytes.Length == 0) return new TransferMigrationReview { Area = area };
        return await places.InAsync(run.TargetTenantId, async sp =>
        {
            var (_, rows, needSecret) = await ReviewInTargetAsync(sp, source, run, ct).ConfigureAwait(false);
            var review = new TransferMigrationReview { Area = area };
            var issues = new List<TransferMigrationIssue>();
            foreach (var row in rows)
            {
                if (needSecret.Contains(row.Key))
                {
                    issues.Add(new TransferMigrationIssue { Name = row.Name, Code = DataTransferCodes.SecretRequired });
                    continue;
                }

                switch (Choose(row, run))
                {
                    case ImportRowChoice.ActionCreate:
                        review.New++;
                        break;
                    case ImportRowChoice.ActionUpdate:
                        review.Update++;
                        break;
                    default:
                        if (row.Status == PreviewRow.StatusBlocked)
                        {
                            issues.Add(new TransferMigrationIssue { Name = row.Name, Code = row.ReasonCode ?? DataTransferCodes.InvalidItem, Values = row.ReasonValues });
                        }
                        else
                        {
                            review.Unchanged++;
                        }

                        break;
                }
            }

            review.Blocked = issues.Count;
            review.Issues = issues;
            return review;
        }).ConfigureAwait(false);
    }

    public async Task<ImportResult> ApplyAsync(TransferMigrationRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var source = await ReadSourceAsync(run, ct).ConfigureAwait(false);
        if (source.Bytes.Length == 0) return new ImportResult { Format = area };
        return await places.InAsync(run.TargetTenantId, async sp =>
        {
            var (envelope, rows, needSecret) = await ReviewInTargetAsync(sp, source, run, ct).ConfigureAwait(false);
            var helper = sp.GetRequiredService<IDataTransferHelper>();
            var choices = rows.Select(row => needSecret.Contains(row.Key)
                    ? new ImportRowChoice { Key = row.Key, Action = ImportRowChoice.ActionSkip }
                    : new ImportRowChoice
                    {
                        Key = row.Key,
                        Action = Choose(row, run),
                        CurrentHash = row.CurrentHash,
                        Fields = SecretFields(row, source.Secrets, helper),
                    })
                .ToList();

            var handler = sp.GetRequiredService<TransferHandlerRegistry>().Resolve(sp, area, TransferKinds.Import) as ITransferImportHandler
                ?? throw new DataTransferException(DataTransferCodes.HandlerMissing, 404);
            var result = await handler.ApplyAsync(
                new TransferImportContext(run.JobId, area, envelope.Format, envelope.Items, envelope.MaskedValues, envelope.SchemaVersion, choices, SamePlace: false),
                ct).ConfigureAwait(false);

            // A row left out for want of a secret says so, not "skipped by the user".
            foreach (var row in result.Rows.Where(r => needSecret.Contains(r.Key)))
            {
                row.ReasonCode = DataTransferCodes.SecretRequired;
            }

            return result;
        }).ConfigureAwait(false);
    }

    /// <summary>New → create; changed → update when the switch is on; anything else is left.</summary>
    internal static string Choose(PreviewRow row, TransferMigrationRun run) => row.Status switch
    {
        PreviewRow.StatusNew => ImportRowChoice.ActionCreate,
        PreviewRow.StatusChanged when run.UpdateExisting => ImportRowChoice.ActionUpdate,
        _ => ImportRowChoice.ActionSkip,
    };

    private sealed record SourceFile(byte[] Bytes, IReadOnlyList<IReadOnlyDictionary<string, string>> Secrets);

    /// <summary>The area's export of every item in the source, and its secrets when the switch is on.</summary>
    private Task<SourceFile> ReadSourceAsync(TransferMigrationRun run, CancellationToken ct) =>
        places.InAsync(run.SourceTenantId, async sp =>
        {
            var definition = Definition(sp);
            if (sp.GetRequiredService<TransferHandlerRegistry>().Resolve(sp, area, TransferKinds.Export) is not ITransferExportHandler export)
            {
                throw new DataTransferException(DataTransferCodes.HandlerMissing, 404);
            }

            using var output = new MemoryStream();
            try
            {
                await export.RunAsync(new TransferExportContext(run.JobId, area, [], null, output), ct).ConfigureAwait(false);
            }
            catch (DataTransferException ex) when (ex.Code == DataTransferCodes.ExportNoItems)
            {
                // Nothing of this feature in the source: nothing to move.
                return new SourceFile([], []);
            }

            var bytes = output.ToArray();

            IReadOnlyList<IReadOnlyDictionary<string, string>> secrets = [];
            if (run.CopySecrets && Reader(sp) is { } reader)
            {
                var items = sp.GetRequiredService<IDataTransferHelper>().Unwrap(bytes, ReadOptions(definition)).Items;
                secrets = await reader.ReadAsync(items, ct).ConfigureAwait(false);
            }

            return new SourceFile(bytes, secrets);
        });

    /// <summary>The target's review of the source file, as an import preview would show it, and the rows that need a secret.</summary>
    private async Task<(UnwrappedEnvelope Envelope, IReadOnlyList<PreviewRow> Rows, HashSet<string> NeedSecret)> ReviewInTargetAsync(
        IServiceProvider sp, SourceFile source, TransferMigrationRun run, CancellationToken ct)
    {
        var definition = Definition(sp);
        var helper = sp.GetRequiredService<IDataTransferHelper>();
        var previewer = sp.GetServices<ITransferImportPreviewer>().FirstOrDefault(p => p.Area == area)
            ?? throw new DataTransferException(DataTransferCodes.HandlerMissing, 404);
        var envelope = helper.Unwrap(source.Bytes, ReadOptions(definition));
        definition.Prepare(envelope, helper);
        var preview = await previewer.PreviewAsync(new TransferImportInput(envelope, SamePlace: false), ct).ConfigureAwait(false);
        if (definition.Kind == TransferAreaKind.UpdateOnly)
        {
            foreach (var row in preview.Rows.Where(r => r.Status == PreviewRow.StatusNew))
            {
                row.Status = PreviewRow.StatusBlocked;
                row.ReasonCode = DataTransferCodes.NotFoundHere;
            }
        }

        var needSecret = new HashSet<string>(StringComparer.Ordinal);
        if (Reader(sp) is { } reader)
        {
            foreach (var row in preview.Rows.Where(r => r.Status == PreviewRow.StatusNew))
            {
                var index = IndexOf(row.Key);
                if (index is null || index >= envelope.Items.Count) continue;
                var copied = run.CopySecrets && index < source.Secrets.Count && source.Secrets[index.Value].Count > 0;
                if (!copied && reader.NeedsSecretToCreate(envelope.Items[index.Value])) needSecret.Add(row.Key);
            }
        }

        return (envelope, preview.Rows, needSecret);
    }

    /// <summary>The row's copied secrets, encrypted for the job like typed ones; only fields the row offers.</summary>
    private static Dictionary<string, JsonNode?>? SecretFields(PreviewRow row, IReadOnlyList<IReadOnlyDictionary<string, string>> secrets, IDataTransferHelper helper)
    {
        var index = IndexOf(row.Key);
        if (index is null || index >= secrets.Count || secrets[index.Value].Count == 0) return null;
        var offered = row.Fields.Select(f => f.Field).ToHashSet(StringComparer.Ordinal);
        var fields = secrets[index.Value]
            .Where(s => offered.Contains(s.Key) && !string.IsNullOrEmpty(s.Value))
            .ToDictionary(s => s.Key, s => (JsonNode?)JsonValue.Create(helper.ProtectInput(s.Value)), StringComparer.Ordinal);
        return fields.Count == 0 ? null : fields;
    }

    private static int? IndexOf(string key) =>
        int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : null;

    private TransferArea Definition(IServiceProvider sp) =>
        sp.GetRequiredService<TransferAreaRegistry>().Find(area) ?? throw new DataTransferException(DataTransferCodes.HandlerMissing, 404);

    private ITransferSecretReader? Reader(IServiceProvider sp) =>
        sp.GetServices<ITransferSecretReader>().FirstOrDefault(r => r.Area == area);

    private static EnvelopeReadOptions ReadOptions(TransferArea definition) => new()
    {
        ExpectedFormat = definition.Format,
        CurrentVersion = definition.FormatVersion,
        MaxFileBytes = MigrationFileBytes,
        ReadLegacy = definition.ReadLegacy,
    };
}
