using System.Text.Json;
using Api.Composition.Logic;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Service;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    // What the blocks-functions service calls on OS, outside /api (no tenant key; the bearer token is checked against
    // the configured value). Machine-to-machine contract, so not in the area's Swagger document.

    /// <summary>Pod events, audit events and build records of the service (FN_OS_MONITOR_URL).</summary>
    [ApiController]
    [AllowAnonymous]
    [ApiExplorerSettings(IgnoreApi = true)]
    public sealed class FunctionAppMonitorSinkController(IFunctionAppMonitorIntakeService monitor, IServiceCallerAuthenticator auth) : ControllerBase // NOSONAR S6931 — fixed contract path outside /api
    {
        public const int MaxBodyBytes = 8 * 1024 * 1024;

        [HttpPost("~/fn/monitor/service-batches")]
        [RequestSizeLimit(MaxBodyBytes)]
        public async Task<IActionResult> ServiceBatch([FromBody] JsonElement body)
        {
            auth.RequireMonitor(BearerToken.From(Request));
            await monitor.StoreServiceBatchAsync(FunctionAppJson.Read<ServiceMonitorBatch>(body), HttpContext.RequestAborted);
            return NoContent();
        }
    }

    /// <summary>The service's deploy result (FN_OS_CALLBACK_URL): build record, lockfile, live commit.</summary>
    [ApiController]
    [AllowAnonymous]
    [ApiExplorerSettings(IgnoreApi = true)]
    public sealed class FunctionAppDeployCallbackController(IDeployCallbackService callbacks) : ControllerBase // NOSONAR S6931 — fixed contract path outside /api
    {
        /// <summary>The callback carries the lockfile (max 5 MiB) and the build report.</summary>
        public const int MaxBodyBytes = 8 * 1024 * 1024;

        [HttpPost("~/fn/service/deploys/callback")]
        [RequestSizeLimit(MaxBodyBytes)]
        public async Task<IActionResult> DeployCallback([FromBody] JsonElement body)
        {
            await callbacks.HandleAsync(BearerToken.From(Request), body, HttpContext.RequestAborted);
            return NoContent();
        }
    }

    /// <summary>The public key set the service checks OS tokens with (FN_OS_JWKS_URL).</summary>
    [ApiController]
    [AllowAnonymous]
    [ApiExplorerSettings(IgnoreApi = true)]
    public sealed class FunctionAppJwksController(IOsServiceTokenIssuer tokens) : ControllerBase // NOSONAR S6931 — fixed contract path outside /api
    {
        [HttpGet("~/fn/.well-known/jwks.json")]
        public OsJsonWebKeySet Jwks() => tokens.Jwks();
    }
}
