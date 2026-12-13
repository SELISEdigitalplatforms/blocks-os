using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Microsoft.AspNetCore.Http;

namespace Workflow.DomainService.Transfer
{
    /// <summary>The answer of <c>Workflow/ImportApply</c>.</summary>
    public sealed record WorkflowImportStarted(string ImportId, string Status, int ItemCount);

    /// <summary>
    /// The import endpoints (spec #284 6.2, 6.4, 6.5): read a file once, preview it (read-only), and start the apply job.
    /// None of them writes a workflow; only the apply job (<see cref="WorkflowImportApplyHandler"/>) does.
    /// </summary>
    public sealed class WorkflowImportPreviewService
    {
        private readonly IDataTransferHelper _helper;
        private readonly WorkflowImportFieldRules _rules;
        private readonly IDataTransferJobService _jobs;
        private readonly WorkflowImportMatcher? _matcher;

        public WorkflowImportPreviewService(IDataTransferHelper helper, WorkflowImportFieldRules rules, IDataTransferJobService jobs, WorkflowImportMatcher? matcher = null)
        {
            _helper = helper;
            _rules = rules;
            _jobs = jobs;
            _matcher = matcher;
        }

        internal static EnvelopeReadOptions ReadOptions { get; } = new()
        {
            ExpectedFormat = WorkflowTransferFormat.Name,
            CurrentVersion = WorkflowTransferFormat.CurrentVersion,
            ReadLegacy = WorkflowLegacyReader.Read,
        };

        /// <summary><c>ImportRead</c>: the checked file with v1 items (a v0 file converted, its masked values listed).</summary>
        public async Task<UnwrappedEnvelope> ReadAsync(IFormFile? file, CancellationToken ct)
        {
            var bytes = await _helper.ReadUploadAsync(file, ct).ConfigureAwait(false);
            var envelope = _helper.Unwrap(bytes, ReadOptions);
            if (envelope.IsLegacy)
            {
                envelope.MaskedValues = WorkflowLegacyReader.MaskedValues(envelope.Items, _helper);
            }
            else
            {
                envelope.Items = envelope.Items.Select(WorkflowLegacyReader.KnownProperties).ToList();
            }

            return envelope;
        }

        /// <summary><c>ImportPreview</c>: one row per item; saves and queues nothing.</summary>
        public async Task<ImportPreview> PreviewAsync(ImportPreviewRequest<JsonObject>? request, CancellationToken ct)
        {
            var items = request?.Items ?? [];
            _helper.EnsureItemCount(items.Count);
            var check = await _rules.CheckAsync(items, request?.MaskedValues ?? [], ct).ConfigureAwait(false);
            if (_matcher is null) return new ImportPreview { Rows = check.Rows, Secrets = check.Secrets };

            // Revision 6.12: rows that match a workflow of this project become changed or same.
            var tenantId = Blocks.Genesis.BlocksContext.GetContext()?.TenantId ?? string.Empty;
            await _matcher.MatchAsync(items, check.Rows, check.AlertTargets, tenantId, ct).ConfigureAwait(false);
            return new ImportPreview { Rows = check.Rows, Secrets = check.Secrets, Mode = WorkflowImportMatcher.Mode };
        }

        /// <summary>
        /// <c>ImportApply</c>: checks only the item count and that each choice names an item once (<c>INVALID_CHOICES</c>),
        /// then queues the job. Every row check runs again in the job.
        /// </summary>
        public async Task<WorkflowImportStarted> StartApplyAsync(ImportApplyRequest<JsonObject>? request, CancellationToken ct)
        {
            var items = request?.Items ?? [];
            _helper.EnsureItemCount(items.Count);
            // Keys only: no recomputed rows here, so the returned checks are not used.
            _helper.ValidateChoices(request!, []);

            var started = await _jobs.StartImportAsync(
                new StartImportJob(TransferAreas.Workflow, WorkflowTransferFormat.Name, items, request!.MaskedValues ?? [], request.SourceVersion, request.Rows ?? []),
                ct).ConfigureAwait(false);
            return new WorkflowImportStarted(started.JobId, started.Status, items.Count);
        }
    }
}
