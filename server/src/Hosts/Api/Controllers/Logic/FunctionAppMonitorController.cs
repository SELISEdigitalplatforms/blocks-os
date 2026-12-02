using Blocks.Genesis;
using Functions.DomainService.TenantApp.Monitor;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>Stored monitor data of the project's Function App (<c>/api/logic/functionapp/monitor/...</c>).</summary>
    [ApiController]
    [Route("functionapp/monitor")]
    public sealed class FunctionAppMonitorController(IFunctionAppMonitorQueryService monitor) : ControllerBase
    {
        private const string Read = "blocks-logic::function::read";

        [HttpGet("runs")]
        [ProtectedEndPoint(Read)]
        public Task<FunctionAppPage<FunctionAppRunEntity>> Runs(
            [FromQuery] string? functionId, [FromQuery] string? outcome, [FromQuery] string? trigger, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
            [FromQuery] int page = 0, [FromQuery] int size = 20)
            => monitor.GetRunsAsync(TenantId(), new FunctionAppRunQuery(functionId, outcome, trigger, from, to), page, size, HttpContext.RequestAborted);

        [HttpGet("logs")]
        [ProtectedEndPoint(Read)]
        public Task<FunctionAppPage<FunctionAppRunLogEntity>> Logs(
            [FromQuery] string? functionId, [FromQuery] string? level, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
            [FromQuery] int page = 0, [FromQuery] int size = 20)
            => monitor.GetLogsAsync(TenantId(), new FunctionAppLogQuery(functionId, level, from, to), page, size, HttpContext.RequestAborted);

        [HttpGet("runs/{requestId}")]
        [ProtectedEndPoint(Read)]
        public Task<FunctionAppRunDetail> Run(string requestId) => monitor.GetRunAsync(TenantId(), requestId, HttpContext.RequestAborted);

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
        public Task<FunctionAppBuildEntity> Build(string buildId) => monitor.GetBuildAsync(TenantId(), buildId, HttpContext.RequestAborted);

        [HttpGet("audit")]
        [ProtectedEndPoint(Read)]
        public Task<FunctionAppPage<FunctionAppAuditEventEntity>> Audit([FromQuery] int page = 0, [FromQuery] int size = 20)
            => monitor.GetAuditAsync(TenantId(), page, size, HttpContext.RequestAborted);

        private static string TenantId() => BlocksContext.GetContext()?.TenantId ?? string.Empty;
    }
}
