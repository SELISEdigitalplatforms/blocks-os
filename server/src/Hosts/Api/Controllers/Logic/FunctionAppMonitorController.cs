using Blocks.Genesis;
using Functions.DomainService.TenantApp.Monitor;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>Monitor data of the project's Function App (<c>/api/logic/functionapp/monitor/...</c>), read from the stored monitor data. Runs are not here: the console reads them from the Function BE.</summary>
    [ApiController]
    [Route("functionapp/monitor")]
    public sealed class FunctionAppMonitorController(IFunctionAppMonitorQueryService monitor) : ControllerBase
    {
        private const string Read = "blocks-logic::function::read";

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
