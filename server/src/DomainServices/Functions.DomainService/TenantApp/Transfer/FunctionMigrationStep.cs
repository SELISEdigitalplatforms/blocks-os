using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.DataTransfer.Migration;
using Blocks.Genesis;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.Extensions.DependencyInjection;

namespace Functions.DomainService.TenantApp.Transfer
{
    /// <summary>
    /// Environment migration of a project's functions (area <c>functions</c>): the live version of the source is exported
    /// as the export zip, then reviewed and imported into the migrating user's draft in the target, as the import dialog
    /// does, with the choices made by the switches: new files and packages are taken, changed ones only with "Update
    /// existing", files only in the target are kept. Nothing is deployed: the target runs it once its draft is deployed.
    /// A source with nothing live has nothing to move.
    /// </summary>
    public sealed class FunctionMigrationStep(ITransferMigrationPlaces places) : ITransferMigrationStep
    {
        public const string Name = "functions";

        public string Area => Name;

        /// <summary>The logic part runs the Functions services.</summary>
        public string Queue => DataTransferQueues.Jobs;

        /// <summary>Files and packages: new ones, changed ones updated (switch on) or left (switch off), same ones left.</summary>
        public async Task<TransferMigrationReview> ReviewAsync(TransferMigrationRun run, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(run);
            var review = new TransferMigrationReview { Area = Name };
            var zip = await ExportSourceAsync(run, ct).ConfigureAwait(false);
            if (zip is null) return review;
            return await places.InAsync(run.TargetTenantId, sp => TranslateAsync(async () =>
            {
                var preview = await PreviewAsync(sp, run, zip, ct).ConfigureAwait(false);
                await sp.GetRequiredService<IImportPreviewRepository>().DeleteAsync(run.TargetTenantId, preview.PreviewId, ct).ConfigureAwait(false);
                var files = Incoming(preview);
                var changed = files.Count(f => f.Status == ImportFileStatus.Changed) + preview.Packages.Count(p => p.Kind != ImportPackageKind.Add);
                review.New = files.Count(f => f.Status == ImportFileStatus.New) + preview.Packages.Count(p => p.Kind == ImportPackageKind.Add);
                review.Update = run.UpdateExisting ? changed : 0;
                review.Unchanged = SameFiles(zip, files.Count) + (run.UpdateExisting ? 0 : changed);
                return review;
            })).ConfigureAwait(false);
        }

        /// <summary>One row per file and package of the review; files only in the target are not rows (never removed).</summary>
        public async Task<ImportResult> ApplyAsync(TransferMigrationRun run, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(run);
            var zip = await ExportSourceAsync(run, ct).ConfigureAwait(false);
            if (zip is null) return new ImportResult { Format = Name };
            return await places.InAsync(run.TargetTenantId, sp => TranslateAsync(async () =>
            {
                var preview = await PreviewAsync(sp, run, zip, ct).ConfigureAwait(false);
                var rows = new List<ImportResultRow>();
                var files = new List<ImportFileChoice>();
                foreach (var file in Incoming(preview))
                {
                    var isNew = file.Status == ImportFileStatus.New;
                    var take = isNew || run.UpdateExisting;
                    files.Add(file.Conflict
                        ? new ImportFileChoice(file.Path, take, take ? ImportResolution.Incoming : ImportResolution.Mine)
                        : new ImportFileChoice(file.Path, take));
                    rows.Add(Row(file.Path, take, isNew));
                }

                var packages = new List<ImportPackageChoice>();
                foreach (var package in preview.Packages)
                {
                    var isNew = package.Kind == ImportPackageKind.Add;
                    var take = isNew || run.UpdateExisting;
                    packages.Add(new ImportPackageChoice(package.Name, take));
                    rows.Add(Row($"{WorkspacePathRules.PackageJson}#{package.Name}", take, isNew, package.Name));
                }

                if (rows.Exists(r => r.Outcome != ImportResultRow.OutcomeSkipped))
                {
                    await sp.GetRequiredService<IFunctionImportApplyService>().ApplyAsync(
                        run.TargetTenantId, UserId(), preview.PreviewId, new ImportApplyRequest(files, packages, RemoveOnlyHere: false), ct).ConfigureAwait(false);
                }
                else
                {
                    // Nothing to take: the import would refuse an empty apply.
                    await sp.GetRequiredService<IImportPreviewRepository>().DeleteAsync(run.TargetTenantId, preview.PreviewId, ct).ConfigureAwait(false);
                }

                return ImportResult.From(Name, rows);
            })).ConfigureAwait(false);
        }

        /// <summary>The export zip of what is live in the source, or null when nothing is live there.</summary>
        private Task<byte[]?> ExportSourceAsync(TransferMigrationRun run, CancellationToken ct) =>
            places.InAsync(run.SourceTenantId, sp => TranslateAsync(async () =>
            {
                try
                {
                    var file = await sp.GetRequiredService<IFunctionExportService>()
                        .ExportAsync(run.SourceTenantId, UserId(), TransferVersions.Live, ct).ConfigureAwait(false);
                    return (byte[]?)file.Content;
                }
                catch (FunctionAppException ex) when (ex.StatusCode == 404)
                {
                    return null;
                }
            }));

        private static async Task<ImportPreview> PreviewAsync(IServiceProvider sp, TransferMigrationRun run, byte[] zip, CancellationToken ct)
        {
            using var stream = new MemoryStream(zip, writable: false);
            return await sp.GetRequiredService<IFunctionImportService>()
                .PreviewZipAsync(run.TargetTenantId, UserId(), stream, zip.Length, null, ct).ConfigureAwait(false);
        }

        /// <summary>The review's files the import brings (files only in the target are left out).</summary>
        private static List<ImportFileEntry> Incoming(ImportPreview preview) =>
            [.. preview.Files.Where(f => f.Status != ImportFileStatus.OnlyHere)];

        /// <summary>Files of the zip the target's draft already has as they are (package.json is counted as packages).</summary>
        private static int SameFiles(byte[] zip, int listed)
        {
            using var stream = new MemoryStream(zip, writable: false);
            return TransferZip.Read(stream, zip.Length).Files.Keys.Count(p => p != WorkspacePathRules.PackageJson) - listed;
        }

        private static ImportResultRow Row(string key, bool take, bool isNew, string? name = null) => new()
        {
            Key = key,
            Name = name ?? key,
            Outcome = !take ? ImportResultRow.OutcomeSkipped : isNew ? ImportResultRow.OutcomeCreated : ImportResultRow.OutcomeUpdated,
        };

        private static string UserId() => BlocksContext.GetContext()?.UserId ?? string.Empty;

        /// <summary>A refusal of the Functions services as the migration's reason code (e.g. <c>FN_CONFLICT</c>).</summary>
        private static async Task<T> TranslateAsync<T>(Func<Task<T>> work)
        {
            try
            {
                return await work().ConfigureAwait(false);
            }
            catch (FunctionAppException ex)
            {
                throw new DataTransferException(ex.Code, ex.StatusCode);
            }
        }
    }

    public static class FunctionMigrationServiceCollectionExtensions
    {
        /// <summary>The <c>functions</c> migration step (Api for the review, the logic worker part for the apply).</summary>
        public static IServiceCollection AddFunctionMigration(this IServiceCollection services) =>
            services.AddTransferMigrationStep<FunctionMigrationStep>();
    }
}
