using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;

namespace Workflow.DomainService.Transfer
{
    /// <summary>
    /// The workflow rows of an import (spec #284 6.4, revision 6.12): the field rules, then, for a file from this project
    /// and organization, the match with the workflow of the same id. Saves nothing; only the apply job
    /// (<see cref="WorkflowImportApplyHandler"/>) writes.
    /// </summary>
    public sealed class WorkflowImportPreviewService : ITransferImportPreviewer
    {
        private readonly WorkflowImportFieldRules _rules;
        private readonly WorkflowImportMatcher _matcher;

        public WorkflowImportPreviewService(WorkflowImportFieldRules rules, WorkflowImportMatcher matcher)
        {
            _rules = rules;
            _matcher = matcher;
        }

        public string Area => TransferAreas.Workflow;

        public async Task<ImportPreview> PreviewAsync(TransferImportInput input, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(input);
            var items = input.Envelope.Items;
            var check = await _rules.CheckAsync(items, input.Envelope.MaskedValues, ct).ConfigureAwait(false);
            if (input.SamePlace)
            {
                var tenantId = Blocks.Genesis.BlocksContext.GetContext()?.TenantId ?? string.Empty;
                await _matcher.MatchAsync(items, check.Rows, check.AlertTargets, tenantId, ct).ConfigureAwait(false);
            }

            return new ImportPreview { Rows = check.Rows, Secrets = check.Secrets, Mode = WorkflowImportMatcher.Mode };
        }
    }
}
