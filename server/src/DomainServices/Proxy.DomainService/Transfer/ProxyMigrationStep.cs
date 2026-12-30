using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.DataTransfer.Migration;
using Microsoft.Extensions.DependencyInjection;
using Proxy.DomainService.Dtos;
using Proxy.DomainService.Repositories;
using Proxy.DomainService.Services;
using Proxy.DomainService.Utils;

namespace Proxy.DomainService.Transfer
{
    /// <summary>
    /// The proxies step of an environment migration: every proxy of the source is exported as its own file, then
    /// previewed and applied in the target with <see cref="IProxyTransferService"/>. A new proxy is created; a changed one
    /// is updated with "take incoming" only when the switch is on. Nothing is deleted in the target. Secrets travel by
    /// name only, as in the import: there is nothing to copy.
    /// </summary>
    public sealed class ProxyMigrationStep(ITransferMigrationPlaces places) : ITransferMigrationStep
    {
        public const string AreaName = "proxies";

        internal const int PageSize = 100;

        public string Area => AreaName;

        /// <summary>The logic worker part's transfer job queue.</summary>
        public string Queue => DataTransferQueues.Jobs;

        public async Task<TransferMigrationReview> ReviewAsync(TransferMigrationRun run, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(run);
            var files = await ExportSourceAsync(run).ConfigureAwait(false);
            return await places.InAsync(run.TargetTenantId, async sp =>
            {
                var transfer = sp.GetRequiredService<IProxyTransferService>();
                var review = new TransferMigrationReview { Area = AreaName };
                var issues = new List<TransferMigrationIssue>();
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var preview = await transfer.PreviewAsync(run.TargetTenantId, file).ConfigureAwait(false);
                    if (Issue(file, preview) is { } issue)
                    {
                        issues.Add(issue);
                        continue;
                    }

                    switch (preview.Data!.Status)
                    {
                        case ProxyTransferService.StatusNew:
                            review.New++;
                            break;
                        case ProxyTransferService.StatusChanged when run.UpdateExisting:
                            review.Update++;
                            break;
                        default:
                            review.Unchanged++;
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
            var files = await ExportSourceAsync(run).ConfigureAwait(false);
            return await places.InAsync(run.TargetTenantId, async sp =>
            {
                var transfer = sp.GetRequiredService<IProxyTransferService>();
                var rows = new List<ImportResultRow>();
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var row = new ImportResultRow { Key = ItemIdOf(file), Name = NameOf(file), Outcome = ImportResultRow.OutcomeSkipped };
                    rows.Add(row);
                    var preview = await transfer.PreviewAsync(run.TargetTenantId, file).ConfigureAwait(false);
                    if (Issue(file, preview) is { } issue)
                    {
                        row.ReasonCode = issue.Code;
                        row.Values = issue.Values;
                        continue;
                    }

                    var status = preview.Data!.Status;
                    var isNew = status == ProxyTransferService.StatusNew;
                    if (!isNew && !(status == ProxyTransferService.StatusChanged && run.UpdateExisting))
                    {
                        row.ReasonCode = DataTransferCodes.SkippedByUser;
                        continue;
                    }

                    var applied = await transfer.ApplyAsync(run.TargetTenantId, new ProxyImportApplyRequestDto
                    {
                        File = file,
                        Resolution = ProxyTransferService.TakeIncoming,
                        ExpectedVersion = isNew ? null : preview.Data.CurrentVersion,
                    }).ConfigureAwait(false);
                    if (applied.IsSuccess)
                    {
                        row.Outcome = applied.Data?.Applied == true
                            ? isNew ? ImportResultRow.OutcomeCreated : ImportResultRow.OutcomeUpdated
                            : ImportResultRow.OutcomeSkipped;
                        row.NewId = applied.Data?.Applied == true ? applied.Data.ItemId : null;
                        row.ReasonCode = applied.Data?.Applied == true ? null : DataTransferCodes.SkippedByUser;
                        continue;
                    }

                    row.Outcome = ImportResultRow.OutcomeFailed;
                    row.ReasonCode = applied.Code switch
                    {
                        ProxyErrorCodes.VersionConflict => DataTransferCodes.TargetChanged,
                        ProxyErrorCodes.Validation => DataTransferCodes.ValidationFailed,
                        _ => isNew ? DataTransferCodes.CreateFailed : DataTransferCodes.UpdateFailed,
                    };
                    row.Values = Values(applied.Code);
                }

                return ImportResult.From(AreaName, rows);
            }).ConfigureAwait(false);
        }

        /// <summary>Every proxy of the source as its export file.</summary>
        private Task<List<ProxyExportFile>> ExportSourceAsync(TransferMigrationRun run) =>
            places.InAsync(run.SourceTenantId, async sp =>
            {
                var repository = sp.GetRequiredService<IProxyRepository>();
                var transfer = sp.GetRequiredService<IProxyTransferService>();
                var files = new List<ProxyExportFile>();
                for (var page = 0; ; page++)
                {
                    var proxies = await repository.GetAllAsync(run.SourceTenantId, null, null, PageSize, page).ConfigureAwait(false);
                    foreach (var proxy in proxies)
                    {
                        // A proxy deleted meanwhile is not exported (404): nothing to move.
                        var export = await transfer.ExportAsync(run.SourceTenantId, proxy.ItemId).ConfigureAwait(false);
                        if (export.IsSuccess && export.Data is not null)
                            files.Add(export.Data);
                    }

                    if (proxies.Count < PageSize)
                        return files;
                }
            });

        /// <summary>Why a file can't move here: a refused file, or a blocked preview; null when it can.</summary>
        private static TransferMigrationIssue? Issue(ProxyExportFile file, ProxyTransferResponse<ProxyImportResultDto> preview)
        {
            if (!preview.IsSuccess || preview.Data is null)
                return new TransferMigrationIssue { Name = NameOf(file), Code = DataTransferCodes.InvalidItem, Values = Values(preview.Code) };
            if (preview.Data.Status != ProxyTransferService.StatusBlocked)
                return null;
            return new TransferMigrationIssue
            {
                Name = NameOf(file),
                Code = preview.Data.ReasonCode == "slugConflict" ? DataTransferCodes.SameNameExists : DataTransferCodes.InvalidItem,
                Values = Values(preview.Data.ReasonCode),
            };
        }

        private static Dictionary<string, JsonNode?> Values(string? reason) =>
            new(StringComparer.Ordinal) { ["reason"] = reason };

        private static string ItemIdOf(ProxyExportFile file) => file.Proxy?["itemId"]?.GetValue<string>() ?? string.Empty;

        private static string? NameOf(ProxyExportFile file) => file.Proxy?["name"]?.GetValue<string>() ?? file.Proxy?["slug"]?.GetValue<string>();
    }

    public static class ProxyMigrationServiceCollectionExtensions
    {
        /// <summary>Registers the proxies step of an environment migration (needs <c>AddProxyServices</c> and <c>AddTransferMigration</c>).</summary>
        public static IServiceCollection AddProxyMigrationStep(this IServiceCollection services) =>
            services.AddTransferMigrationStep<ProxyMigrationStep>();
    }
}
