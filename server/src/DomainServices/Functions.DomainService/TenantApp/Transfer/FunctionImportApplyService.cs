using System.Globalization;
using Functions.DomainService.TenantApp.Audit;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Transfer
{
    /// <summary>
    /// Step 3 of an import: the reviewed choices become draft changes in one step (same checks and permission registration
    /// as a save). Refused with 409 when the draft changed since the review; the review is used once. Live is untouched:
    /// nothing runs until the user deploys, and discarding the draft changes undoes the import.
    /// </summary>
    public interface IFunctionImportApplyService
    {
        Task<ImportApplyResult> ApplyAsync(string tenantId, string userId, string previewId, ImportApplyRequest request, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionImportApplyService"/>
    public sealed class FunctionImportApplyService(
        ITransferReader reader, IImportPreviewRepository previews, IWorkspaceImportWriter writer, IFunctionAppAuditWriter audit) : IFunctionImportApplyService
    {
        public const string DraftChanged = "Your draft changed after the review. Review the import again.";

        public async Task<ImportApplyResult> ApplyAsync(string tenantId, string userId, string previewId, ImportApplyRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            var preview = await FunctionImportService.LoadPreviewAsync(previews, tenantId, userId, previewId, cancellationToken);
            var draft = await reader.LoadDraftAsync(tenantId, userId, cancellationToken);
            if (draft.Copy.Version != preview.DraftVersion) throw FunctionAppException.Conflict(DraftChanged);

            var incoming = await reader.ContentsAsync(tenantId, preview.Incoming, cancellationToken);
            var sides = new ImportSides(draft.Files, draft.Base, incoming);
            var changes = ImportChanges.Build(ImportPlanner.Plan(sides), sides, request);
            if (changes.Puts.Count == 0 && changes.Deletes.Count == 0)
                throw FunctionAppException.BadRequest("Nothing to import: every change is turned off or kept as yours.");

            var conflicts = await ConflictSidesAsync(tenantId, changes.ToEdit, cancellationToken);
            var (saved, result) = await writer.WriteAsync(tenantId, userId, preview.DraftVersion, new WorkspaceImportChanges(changes.Puts, changes.Deletes, conflicts), cancellationToken);
            if (!saved) throw FunctionAppException.Conflict(DraftChanged);

            await previews.DeleteAsync(tenantId, preview.Id, cancellationToken);
            await audit.WriteAsync(tenantId, "project.import", userId, new Dictionary<string, string>
            {
                ["source"] = preview.SourceKind,
                ["from"] = preview.SourceLabel,
                ["added"] = changes.Added.ToString(CultureInfo.InvariantCulture),
                ["changed"] = changes.Changed.ToString(CultureInfo.InvariantCulture),
                ["removed"] = changes.Deletes.Count.ToString(CultureInfo.InvariantCulture),
                ["conflicts"] = changes.Resolved.ToString(CultureInfo.InvariantCulture),
            }, cancellationToken);
            return new ImportApplyResult(result.Version, changes.Added, changes.Changed, changes.Deletes.Count, changes.Resolved,
                [.. changes.ToEdit.Select(c => c.Path)], changes.Packages, result.Findings.Count);
        }

        /// <summary>The sides of each "Edit both" file, stored so the merge editor can show them.</summary>
        private async Task<List<WorkspaceImportConflict>> ConflictSidesAsync(string tenantId, IReadOnlyList<ImportConflict> toEdit, CancellationToken cancellationToken)
        {
            var result = new List<WorkspaceImportConflict>();
            foreach (var conflict in toEdit)
            {
                var sides = new Dictionary<string, string>(StringComparer.Ordinal) { ["mine"] = conflict.Mine, ["incoming"] = conflict.Incoming };
                if (conflict.Base is not null) sides["base"] = conflict.Base;
                var refs = (await reader.StoreAsync(tenantId, sides, cancellationToken)).ToDictionary(r => r.Path, r => r.Hash, StringComparer.Ordinal);
                result.Add(new WorkspaceImportConflict(conflict.Path, refs.GetValueOrDefault("base"), refs["incoming"], refs["mine"]));
            }
            return result;
        }
    }
}
