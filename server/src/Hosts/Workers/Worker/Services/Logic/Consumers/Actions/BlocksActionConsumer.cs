using Blocks.Genesis;
using Workflow.DomainService.Actions;

namespace Logic.Worker.Consumers.Actions
{
    /// <summary>
    /// Consumes <see cref="BlocksAction"/> from the workflow action queue (<see cref="ActionConstants.WorkflowQueue"/>) and
    /// starts the workflows of the action. Blocks actions for functions (<see cref="ActionConstants.FunctionQueue"/>) are
    /// read by the blocks-functions service, not here: this worker only declares that queue. A message that still comes
    /// from it (an old configuration) is left alone, so a function action never starts workflows by mistake.
    /// The tenant is the message's (<see cref="BlocksContext"/>), never the data's.
    /// </summary>
    public class BlocksActionConsumer : IConsumer<BlocksAction>
    {
        private readonly IActionWorkflowTriggerService _workflows;
        private readonly ILogger<BlocksActionConsumer> _logger;

        public BlocksActionConsumer(IActionWorkflowTriggerService workflows, ILogger<BlocksActionConsumer> logger)
        {
            _workflows = workflows;
            _logger = logger;
        }

        public async Task Consume(BlocksAction context)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (!StartsWorkflows(MessageContext.Queue))
            {
                _logger.LogWarning("BlocksActionConsumer: action {Action} ({EventId}) came from the function queue; the blocks-functions service delivers it", context.Action, context.Id);
                return;
            }

            _logger.LogInformation("BlocksActionConsumer: received action {Action} ({EventId})", context.Action, context.Id);
            try
            {
                await _workflows.StartAsync(context);
            }
            catch (Exception ex)
            {
                // As before: logged and completed (each workflow start has its own dedupe and retries).
                _logger.LogError(ex, "Action {Action} ({EventId}) failed for workflows", context.Action, context.Id);
            }
        }

        /// <summary>False only for the function queue (the blocks-functions service reads it); an unknown queue starts workflows.</summary>
        internal static bool StartsWorkflows(string? queue) => queue != ActionConstants.FunctionQueue;
    }
}
