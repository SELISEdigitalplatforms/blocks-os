using Blocks.Genesis;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// What OS owns around a deploy of the project's Function App (<c>/api/logic/functionapp/...</c>): the plan and the
    /// recorded result. The console calls the blocks-functions service itself for deploy, rollback, status, live, runs,
    /// logs and scans; OS never calls it.
    /// </summary>
    [ApiController]
    [Route("functionapp")]
    public sealed class FunctionAppDeployController(IFunctionAppPlanService plans, IDeployResultService results) : ControllerBase
    {
        private const string Read = "blocks-logic::function::read";
        private const string Manage = "blocks-logic::function::manage";

        /// <summary>The plan OS keeps for the project (null = the service defaults).</summary>
        [HttpGet("plan")]
        [ProtectedEndPoint(Read)]
        public Task<FunctionAppPlan?> GetPlan() => plans.GetAsync(TenantId(), HttpContext.RequestAborted);

        /// <summary>Stores the plan on <c>FunctionAppTenants.Plan</c>; the Function BE reads it from there.</summary>
        [HttpPut("plan")]
        [ProtectedEndPoint(Manage)]
        public Task<FunctionAppPlan> SetPlan([FromBody] FunctionAppPlan plan)
            => plans.SetAsync(TenantId(), BlocksContext.GetContext()?.UserId, plan, HttpContext.RequestAborted);

        /// <summary>
        /// The console's record of a deploy or rollback that succeeded: the live commit, the build's lockfile and the
        /// function permissions. Safe to send again (once per deploy id). Answers the settings view.
        /// </summary>
        [HttpPost("live")]
        [ProtectedEndPoint(Manage)]
        public Task<FunctionAppSettingsView> RecordLive([FromBody] RecordLiveRequest request)
            => results.RecordLiveAsync(TenantId(), request, BlocksContext.GetContext()?.UserId, HttpContext.RequestAborted);

        private static string TenantId() => BlocksContext.GetContext()?.TenantId ?? string.Empty;
    }
}
