using System.Text.Json;
using Api.Composition.Logic;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Runtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// The OS runtime API for the Function App pods (blocks-functions os-runtime.yaml). Outside <c>/api</c> on purpose:
    /// the broker sends no <c>x-blocks-key</c>; the tenant comes from its own token (start token or session token).
    /// FN_OS_URL of the pods = the OS host; the paths are the contract's (<c>/fn/runtime/...</c>).
    /// </summary>
    [ApiController]
    [AllowAnonymous]
    // Machine-to-machine contract (blocks-functions openapi), not part of the area's Swagger document.
    [ApiExplorerSettings(IgnoreApi = true)]
    public sealed class FunctionAppRuntimeController(IFunctionRuntimeService runtime, IFunctionAppMonitorIntakeService monitor, IOptions<FunctionAppOptions> options) : ControllerBase // NOSONAR S6931 — fixed contract paths outside /api; a controller route would get the area prefix
    {
        /// <summary>Monitor batch body limit (500 items per list with capped texts fit well under it).</summary>
        public const int MaxBatchBytes = 8 * 1024 * 1024;

        [HttpPost("~/fn/runtime/bootstrap")]
        public Task<BootstrapResponse> Bootstrap()
            => runtime.BootstrapAsync(BearerToken.From(Request), HttpContext.RequestAborted);

        [HttpPost("~/fn/runtime/session/refresh")]
        public Task<SessionRefreshResponse> RefreshSession()
            => runtime.RefreshAsync(BearerToken.From(Request), HttpContext.RequestAborted);

        [HttpGet("~/fn/runtime/secrets/{name}")]
        public Task<SecretResponse> GetSecret(string name)
            => runtime.GetSecretAsync(BearerToken.From(Request), name, HttpContext.RequestAborted);

        [HttpPost("~/fn/runtime/workflows/{workflowId}/start")]
        public Task<WorkflowStartResponse> StartWorkflow(string workflowId, [FromBody] JsonElement body)
            => runtime.StartWorkflowAsync(BearerToken.From(Request), workflowId, FunctionAppJson.Read<WorkflowStartRequest>(body), HttpContext.RequestAborted);

        [HttpPost("~/fn/runtime/monitor/batch")]
        [RequestSizeLimit(MaxBatchBytes)]
        public async Task<IActionResult> MonitorBatch([FromBody] JsonElement body)
        {
            var tenantId = await runtime.AuthenticateAsync(BearerToken.From(Request), options.Value.Runtime.MonitorBatchesPerMinute, "monitor", HttpContext.RequestAborted);
            await monitor.StoreTenantBatchAsync(tenantId, FunctionAppJson.Read<TenantMonitorBatch>(body), HttpContext.RequestAborted);
            return NoContent();
        }
    }
}
