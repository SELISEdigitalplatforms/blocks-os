using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using Microsoft.AspNetCore.Http;
using Workflow.DomainService.Repositories;

namespace Workflow.DomainService.Transfer
{
    /// <summary><c>POST Workflow/Export</c>: <c>{ "workflowIds": [...] }</c> or <c>{ "all": true }</c>.</summary>
    public sealed class WorkflowExportRequest
    {
        public IReadOnlyList<string>? WorkflowIds { get; set; }

        public bool? All { get; set; }
    }

    /// <summary>The answer of <c>Workflow/Export</c>.</summary>
    public sealed record WorkflowExportStarted(string ExportId, string Status, int ItemCount);

    /// <summary>
    /// Starts a workflow export job (spec #284 6.3, request part): checks the selection against what the caller may see,
    /// then hands it to S2. The tenant comes from <see cref="BlocksContext"/>.
    /// </summary>
    public sealed class WorkflowExportService
    {
        internal const string WorkflowIdsParameter = "workflowIds";
        internal const string AllParameter = "all";

        private readonly IWorkflowRepository _workflows;
        private readonly IDataTransferJobService _jobs;
        private readonly IDataTransferHelper _helper;

        public WorkflowExportService(IWorkflowRepository workflows, IDataTransferJobService jobs, IDataTransferHelper helper)
        {
            _workflows = workflows;
            _jobs = jobs;
            _helper = helper;
        }

        public async Task<WorkflowExportStarted> StartAsync(WorkflowExportRequest? request, CancellationToken ct)
        {
            var tenantId = BlocksContext.GetContext()?.TenantId ?? string.Empty;
            var max = _helper.Limits.MaxImportItems;
            var all = request?.All == true;
            var ids = request?.WorkflowIds;
            if (all == (ids is not null)
                || (ids is not null && (ids.Count == 0 || ids.Any(string.IsNullOrWhiteSpace) || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count)))
            {
                throw new DataTransferException(WorkflowTransferCodes.ExportSelectionInvalid, StatusCodes.Status400BadRequest);
            }

            int count;
            JsonObject parameters;
            if (all)
            {
                count = (int)Math.Min(await _workflows.GetWorkflowsCountAsync(tenantId, null, null, null, null).ConfigureAwait(false), int.MaxValue);
                if (count == 0) throw new DataTransferException(DataTransferCodes.ExportNoItems, StatusCodes.Status400BadRequest);
                if (count > max) throw TooMany(count, max);
                parameters = new JsonObject { [AllParameter] = true };
            }
            else
            {
                count = ids!.Count;
                if (count > max) throw TooMany(count, max);
                var visible = (await _workflows.GetVisibleWorkflowIdsAsync(tenantId, ids, null).ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal);
                var missing = ids.Where(id => !visible.Contains(id)).ToList();
                if (missing.Count > 0) throw NotFound(missing);
                parameters = new JsonObject { [WorkflowIdsParameter] = new JsonArray(ids.Select(id => (JsonNode?)id).ToArray()) };
            }

            var started = await _jobs.StartExportAsync(new StartExportJob(TransferAreas.Workflow, parameters, count), ct).ConfigureAwait(false);
            return new WorkflowExportStarted(started.JobId, started.Status, count);
        }

        internal static DataTransferException TooMany(int count, int max) => new(
            DataTransferCodes.ExportTooManyItems,
            StatusCodes.Status400BadRequest,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["count"] = count, ["max"] = max });

        internal static DataTransferException NotFound(IReadOnlyList<string> ids) => new(
            WorkflowTransferCodes.WorkflowNotFound,
            StatusCodes.Status404NotFound,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["ids"] = ids });
    }
}
