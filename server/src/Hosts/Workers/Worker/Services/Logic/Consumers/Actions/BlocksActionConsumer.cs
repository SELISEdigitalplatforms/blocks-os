using Blocks.Genesis;
using Functions.DomainService.TenantApp.Actions;
using Workflow.DomainService.Actions;

namespace Logic.Worker.Consumers.Actions
{
    /// <summary>
    /// Consumes <see cref="BlocksAction"/> from both logic action queues (<see cref="ActionConstants.WorkflowQueue"/> and
    /// <see cref="ActionConstants.FunctionQueue"/>). Genesis routes a message to its consumer by type name only, so one host
    /// has one <see cref="BlocksAction"/> consumer. Genesis sends an action to the queue of each switch that is on, so
    /// the source queue (<see cref="MessageContext.Queue"/>) picks the side: a workflow queue message starts workflows
    /// only, a function queue message goes to the function inbox only; an unknown queue (an older Genesis, a direct
    /// dispatch) runs both, each of which re-reads its own switch and skips what an earlier delivery already started.
    /// The tenant is the message's (<see cref="BlocksContext"/>), never the data's.
    /// </summary>
    public class BlocksActionConsumer : IConsumer<BlocksAction>
    {
        private readonly IActionWorkflowTriggerService _workflows;
        private readonly IFunctionActionTriggerService _functions;
        private readonly ILogger<BlocksActionConsumer> _logger;

        public BlocksActionConsumer(
            IActionWorkflowTriggerService workflows,
            IFunctionActionTriggerService functions,
            ILogger<BlocksActionConsumer> logger)
        {
            _workflows = workflows;
            _functions = functions;
            _logger = logger;
        }

        public async Task Consume(BlocksAction context)
        {
            ArgumentNullException.ThrowIfNull(context);
            _logger.LogInformation("BlocksActionConsumer: received action {Action} ({EventId})", context.Action, context.Id);
            var targets = TargetsOf(MessageContext.Queue);

            if (targets.Workflows)
            {
                try
                {
                    await _workflows.StartAsync(context);
                }
                catch (Exception ex)
                {
                    // The functions still run when the workflow side fails.
                    _logger.LogError(ex, "Action {Action} ({EventId}) failed for workflows", context.Action, context.Id);
                }
            }

            if (targets.Functions) await _functions.StartAsync(context);
        }

        /// <summary>Which sides a message from <paramref name="queue"/> runs (both when the queue is unknown).</summary>
        internal static (bool Workflows, bool Functions) TargetsOf(string? queue) => queue switch
        {
            ActionConstants.WorkflowQueue => (true, false),
            ActionConstants.FunctionQueue => (false, true),
            _ => (true, true),
        };
    }
}
