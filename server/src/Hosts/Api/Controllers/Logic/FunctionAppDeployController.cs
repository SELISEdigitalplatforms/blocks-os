using System.Text.Json;
using Api.Composition.Logic;
using Blocks.Genesis;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Service;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>Deploy and control of the project's Function App (<c>/api/logic/functionapp/...</c>), relayed to the blocks-functions service.</summary>
    [ApiController]
    [Route("functionapp")]
    public sealed class FunctionAppDeployController(IFunctionAppDeployService deploys) : ControllerBase
    {
        private const string Read = "blocks-logic::function::read";
        private const string Manage = "blocks-logic::function::manage";

        [HttpPost("deploys")]
        [ProtectedEndPoint(Manage)]
        public async Task<IActionResult> Deploy([FromBody] DeployCommitRequest request)
            => Accepted(await deploys.DeployAsync(TenantId(), UserId(), request.CommitId, request.Plan, HttpContext.RequestAborted));

        [HttpGet("deploys")]
        [ProtectedEndPoint(Read)]
        public async Task<object> ListDeploys([FromQuery] int page = 0, [FromQuery] int size = 20)
        {
            var (items, total) = await deploys.ListAsync(TenantId(), page, size, HttpContext.RequestAborted);
            return new { items, totalCount = total };
        }

        [HttpGet("deploys/{deployId}")]
        [ProtectedEndPoint(Read)]
        public Task<JsonElement?> GetDeploy(string deployId) => deploys.GetDeployAsync(TenantId(), UserId(), deployId, HttpContext.RequestAborted);

        [HttpGet("deploys/{deployId}/events")]
        [ProtectedEndPoint(Read)]
        public async Task<IActionResult> DeployEvents(string deployId)
            => new FunctionAppStreamResult(await deploys.OpenDeployEventsAsync(TenantId(), UserId(), deployId, HttpContext.RequestAborted));

        [HttpPost("rollback")]
        [ProtectedEndPoint(Manage)]
        public async Task<IActionResult> Rollback() => Accepted(await deploys.RollbackAsync(TenantId(), UserId(), HttpContext.RequestAborted));

        [HttpPost("pause")]
        [ProtectedEndPoint(Manage)]
        public async Task<IActionResult> Pause()
        {
            await deploys.PauseAsync(TenantId(), UserId(), HttpContext.RequestAborted);
            return NoContent();
        }

        [HttpPost("resume")]
        [ProtectedEndPoint(Manage)]
        public async Task<IActionResult> Resume()
        {
            await deploys.ResumeAsync(TenantId(), UserId(), HttpContext.RequestAborted);
            return NoContent();
        }

        [HttpPut("plan")]
        [ProtectedEndPoint(Manage)]
        public Task<JsonElement?> SetPlan([FromBody] JsonElement plan) => deploys.SetPlanAsync(TenantId(), UserId(), plan, HttpContext.RequestAborted);

        [HttpGet("status")]
        [ProtectedEndPoint(Read)]
        public Task<JsonElement?> Status() => deploys.GetStatusAsync(TenantId(), UserId(), HttpContext.RequestAborted);

        [HttpGet("live")]
        [ProtectedEndPoint(Read)]
        public Task<JsonElement?> Live() => deploys.GetLiveAsync(TenantId(), UserId(), HttpContext.RequestAborted);

        [HttpGet("live/stream")]
        [ProtectedEndPoint(Read)]
        public async Task<IActionResult> LiveStream()
            => new FunctionAppStreamResult(await deploys.OpenLiveStreamAsync(TenantId(), UserId(), HttpContext.RequestAborted));

        [HttpGet("functions/{functionId}/logs/stream")]
        [ProtectedEndPoint(Read)]
        public async Task<IActionResult> FunctionLogStream(string functionId)
            => new FunctionAppStreamResult(await deploys.OpenFunctionLogStreamAsync(TenantId(), UserId(), functionId, HttpContext.RequestAborted));

        [HttpGet("runs/{requestId}/tail")]
        [ProtectedEndPoint(Read)]
        public Task<JsonElement?> RunTail(string requestId, [FromQuery] long after = 0)
            => deploys.GetRunLogTailAsync(TenantId(), UserId(), requestId, after, HttpContext.RequestAborted);

        private static string TenantId() => BlocksContext.GetContext()?.TenantId ?? string.Empty;
        private static string? UserId() => BlocksContext.GetContext()?.UserId;
    }
}
