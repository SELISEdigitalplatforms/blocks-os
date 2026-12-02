namespace Functions.DomainService.TenantApp.Runtime
{
    /// <summary>Starts a workflow of a tenant for <c>ctx.workflow.start</c> (runtime API).</summary>
    public interface IFunctionAppWorkflowStarter
    {
        /// <summary>The execution id. Throws <see cref="FunctionAppException"/> 404 when the tenant has no such workflow.</summary>
        Task<string> StartAsync(string tenantId, string workflowId, WorkflowStartRequest request, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Default until the workflow engine has a "start by id with a payload" entry point (it has trigger-specific
    /// starts only): every start answers 404, which the pod reports to the function as "no such workflow".
    /// </summary>
    public sealed class UnavailableWorkflowStarter : IFunctionAppWorkflowStarter
    {
        public Task<string> StartAsync(string tenantId, string workflowId, WorkflowStartRequest request, CancellationToken cancellationToken = default)
            => throw FunctionAppException.NotFound("Workflows cannot be started from the function app yet.");
    }
}
