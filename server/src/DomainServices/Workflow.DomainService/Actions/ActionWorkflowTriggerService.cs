using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using Workflow.DomainService.Entities;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Services;
using Workflow.DomainService.Utils;

namespace Workflow.DomainService.Actions
{
    /// <summary>
    /// Starts every published workflow of the message's tenant whose Action trigger names the received action: one
    /// production execution per workflow, from its published snapshot, once per event id.
    /// </summary>
    public interface IActionWorkflowTriggerService
    {
        /// <summary>Never throws for one workflow's failure: the others still start.</summary>
        Task StartAsync(BlocksAction action);
    }

    /// <inheritdoc cref="IActionWorkflowTriggerService"/>
    /// <remarks>
    /// Genesis completes a message even when its consumer throws (the Service Bus worker dead-letters it), so a read that
    /// fails for a moment (Mongo, Redis) would lose the action. The reads and the start claim are tried again here a few
    /// times; they change nothing, so a retry is safe.
    /// </remarks>
    public sealed class ActionWorkflowTriggerService : IActionWorkflowTriggerService
    {
        /// <summary>The waits before each retry of a read: 4 tries in at most about 4 seconds.</summary>
        public static readonly TimeSpan[] RetryDelays = [TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];

        /// <summary>The trigger node parameter that holds the action name (kept from the Blocks Event node).</summary>
        public const string ActionNameParameter = "eventName";

        private readonly IWorkflowRepository _workflowRepository;
        private readonly IWorkflowVersionRepository _workflowVersionRepository;
        private readonly IWorkflowExecutionService _executionService;
        private readonly IActionsRepository _actions;
        private readonly IActionStartGuard _startGuard;
        private readonly ILogger<ActionWorkflowTriggerService> _logger;
        private readonly TimeProvider _clock;

        public ActionWorkflowTriggerService(
            IWorkflowRepository workflowRepository,
            IWorkflowVersionRepository workflowVersionRepository,
            IWorkflowExecutionService executionService,
            IActionsRepository actions,
            IActionStartGuard startGuard,
            ILogger<ActionWorkflowTriggerService> logger,
            TimeProvider? clock = null)
        {
            _workflowRepository = workflowRepository;
            _workflowVersionRepository = workflowVersionRepository;
            _executionService = executionService;
            _actions = actions;
            _startGuard = startGuard;
            _logger = logger;
            _clock = clock ?? TimeProvider.System;
        }

        public async Task StartAsync(BlocksAction action)
        {
            ArgumentNullException.ThrowIfNull(action);

            // The tenant comes only from the message's bus context. Nothing from the data is logged.
            var tenantId = BlocksContext.GetContext()?.TenantId;
            if (string.IsNullOrEmpty(tenantId))
            {
                _logger.LogError("No tenant in the message context; action {Action} ({EventId}) dropped", action.Action, action.Id);
                return;
            }

            if (string.IsNullOrWhiteSpace(action.Id) || string.IsNullOrWhiteSpace(action.Action))
            {
                _logger.LogWarning("Action without an id or a name dropped in tenant {TenantId}", tenantId);
                return;
            }

            // The switch may have been turned off after Genesis sent it.
            var definition = await RetryAsync(() => _actions.FindAsync(action.Action), action);
            if (definition is not { Workflow: true })
            {
                _logger.LogInformation("Action {Action} ({EventId}) is not on for workflows in tenant {TenantId}; dropped",
                    action.Action, action.Id, tenantId);
                return;
            }

            var workflows = await RetryAsync(() => PublishedSnapshotsAsync(tenantId, action.Action), action);
            _logger.LogInformation("Found {Count} published workflows for action {Action} ({EventId})",
                workflows.Count, action.Action, action.Id);

            var triggerItems = ActionTriggerData.ToTriggerItems(action);
            foreach (var workflow in workflows)
            {
                await QueueAsync(workflow, action, triggerItems, tenantId);
            }
        }

        /// <summary>Runs a read again after <see cref="RetryDelays"/> when it fails; the last failure is thrown.</summary>
        private async Task<T> RetryAsync<T>(Func<Task<T>> read, BlocksAction action)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return await read();
                }
                catch (Exception ex) when (ex is not OperationCanceledException && attempt < RetryDelays.Length)
                {
                    _logger.LogWarning(ex, "Action {Action} ({EventId}): a read failed (try {Try}); trying again", action.Action, action.Id, attempt + 1);
                    await Task.Delay(RetryDelays[attempt], _clock);
                }
            }
        }

        /// <summary>The published version snapshots, exactly as the Data Trigger resolves them: never the draft graph.</summary>
        private async Task<List<WorkflowEntity>> PublishedSnapshotsAsync(string tenantId, string actionName)
        {
            var publishedWorkflows = await _workflowRepository.GetPublishedWorkflowsByActionAsync(tenantId, actionName);
            if (publishedWorkflows.Count == 0) return [];

            var publishedWorkflowIds = publishedWorkflows.Where(item => item.IsPublished).Select(w => w.ItemId).ToArray();
            var versions = await _workflowVersionRepository.GetWorkflowVersionsAsync(tenantId, publishedWorkflowIds);
            var publishedVersionIds = publishedWorkflows.Select(item => item.PublishedVersionId).ToHashSet(StringComparer.Ordinal);
            return versions.Where(v => publishedVersionIds.Contains(v.ItemId)).Select(item => item.Snapshot).ToList();
        }

        private async Task QueueAsync(WorkflowEntity workflow, BlocksAction action, BsonArray triggerItems, string tenantId)
        {
            try
            {
                // One execution per workflow: the first matching Action trigger node, like the Data Trigger.
                var triggerNode = workflow.Nodes.FirstOrDefault(n => IsTriggerFor(n, action.Action));
                if (triggerNode == null)
                {
                    _logger.LogWarning("No Action trigger node found for WorkflowId: {WorkflowId} with action {Action}",
                        workflow.ItemId, action.Action);
                    return;
                }

                await using var claim = await RetryAsync(() => _startGuard.TryClaimAsync(tenantId, workflow.ItemId, action.Id), action);
                if (claim is null)
                {
                    _logger.LogInformation("Skipped WorkflowId: {WorkflowId}: action event {EventId} already started it",
                        workflow.ItemId, action.Id);
                    return;
                }

                // Sent on the consumer's own flow, so the message client stamps the inbound delegation grant
                // (the acting user's) on the node message.
                await _executionService.QueueTriggeredExecutionAsync(workflow, triggerNode, triggerItems, WorkflowExecutionMode.Production);
            }
            catch (Exception ex)
            {
                // Isolates this workflow: the others still start (the queueing itself logs its own failures).
                _logger.LogError(ex, "Failed to start WorkflowId: {WorkflowId} (action {Action})", workflow.ItemId, action.Action);
            }
        }

        private static bool IsTriggerFor(NodeEntity node, string actionName) =>
            node.Type == LogicConstants.ActionTriggerNodeType
            && node.Category == LogicConstants.TriggerCategory
            && node.Parameters != null
            && node.Parameters.TryGetValue(ActionNameParameter, out var value)
            && value.IsString
            && value.AsString == actionName;
    }
}
