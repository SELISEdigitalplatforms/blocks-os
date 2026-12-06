using System.Text.Json;
using Blocks.Genesis;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Service;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>Monitor data of the project's Function App (<c>/api/logic/functionapp/monitor/...</c>). Runs are relayed to the blocks-functions service (FunctionRuns); the rest is read from the stored monitor data.</summary>
    [ApiController]
    [Route("functionapp/monitor")]
    public sealed class FunctionAppMonitorController(IFunctionAppMonitorQueryService monitor, IFunctionAppRunsService runs) : ControllerBase
    {
        private const string Read = "blocks-logic::function::read";

        [HttpGet("runs")]
        [ProtectedEndPoint(Read)]
        public Task<JsonElement?> Runs([FromQuery] FunctionAppRunsQuery query) => runs.ListAsync(TenantId(), UserId(), query, HttpContext.RequestAborted);

        [HttpGet("runs/{requestId}")]
        [ProtectedEndPoint(Read)]
        public Task<JsonElement?> Run(string requestId) => runs.GetAsync(TenantId(), UserId(), requestId, HttpContext.RequestAborted);

        [HttpGet("stats")]
        [ProtectedEndPoint(Read)]
        public Task<IReadOnlyList<FunctionAppMinutePoint>> Stats([FromQuery] DateTime from, [FromQuery] DateTime to, [FromQuery] string? functionId)
            => monitor.GetStatsAsync(TenantId(), from, to, functionId, HttpContext.RequestAborted);

        [HttpGet("pod-events")]
        [ProtectedEndPoint(Read)]
        public Task<FunctionAppPage<FunctionPodEventEntity>> PodEvents([FromQuery] int page = 0, [FromQuery] int size = 20)
            => monitor.GetPodEventsAsync(TenantId(), page, size, HttpContext.RequestAborted);

        [HttpGet("builds")]
        [ProtectedEndPoint(Read)]
        public Task<FunctionAppPage<FunctionAppBuildEntity>> Builds([FromQuery] int page = 0, [FromQuery] int size = 20)
            => monitor.GetBuildsAsync(TenantId(), page, size, HttpContext.RequestAborted);

        [HttpGet("builds/{buildId}")]
        [ProtectedEndPoint(Read)]
        public Task<FunctionAppBuildEntity> Build(string buildId) => monitor.GetBuildAsync(TenantId(), UserId(), buildId, HttpContext.RequestAborted);

        [HttpGet("audit")]
        [ProtectedEndPoint(Read)]
        public Task<FunctionAppPage<FunctionAppAuditEventEntity>> Audit([FromQuery] int page = 0, [FromQuery] int size = 20)
            => monitor.GetAuditAsync(TenantId(), page, size, HttpContext.RequestAborted);

        private static string TenantId() => BlocksContext.GetContext()?.TenantId ?? string.Empty;
        private static string? UserId() => BlocksContext.GetContext()?.UserId;
    }
}
