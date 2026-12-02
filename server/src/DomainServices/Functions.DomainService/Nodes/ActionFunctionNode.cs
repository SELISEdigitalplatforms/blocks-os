using Workflow.DomainService.Nodes;

namespace Functions.DomainService.Nodes
{
    /// <summary>
    /// The workflow "function" step (<c>NodeType "function"</c>). It ran a function of the old runner, which was removed
    /// on 2026-12-02 (hard switch to the Tenant Function App). The Function App has no workflow step yet, so a saved
    /// workflow that still holds this step fails it with a clear reason instead of failing on an unknown node type.
    /// Registered as <c>INodeExecutor</c> by the Api and Worker composition roots.
    /// </summary>
    public class ActionFunctionNode : NodeExecutorBase<ActionFunctionParameters>
    {
        /// <summary>The reason the step fails.</summary>
        public const string NotAvailableMessage =
            "The function step is not available: functions run in the Function App now. "
            + "Call the function over HTTP (/api/fn) or start this workflow from the function instead.";

        public override string NodeType => "function";
        public override string Version => "v1";

        protected override Task<NodeExecutionResult> ExecuteAsync(
            NodeExecutionContext context, ActionFunctionParameters? nodeParameters)
            => Task.FromResult(NodeExecutionResult.Failed(NotAvailableMessage));
    }
}
