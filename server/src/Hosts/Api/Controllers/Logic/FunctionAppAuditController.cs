using Blocks.Genesis;
using Functions.DomainService.TenantApp.Audit;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// The OS audit of the project's Function App (<c>/api/logic/functionapp/monitor/audit</c>): settings, config, plan,
    /// lockfile, live commit and permission changes. Builds, pod events, stats, runs and the service's own audit are read
    /// by the console from the Function BE.
    /// </summary>
    [ApiController]
    [Route("functionapp/monitor")]
    public sealed class FunctionAppAuditController(IFunctionAppAuditQueryService audit) : ControllerBase
    {
        [HttpGet("audit")]
        [ProtectedEndPoint("blocks-logic::function::read")]
        public Task<FunctionAppPage<FunctionAppAuditEventEntity>> Audit([FromQuery] int page = 0, [FromQuery] int size = 20)
            => audit.GetPageAsync(BlocksContext.GetContext()?.TenantId ?? string.Empty, page, size, HttpContext.RequestAborted);
    }
}
