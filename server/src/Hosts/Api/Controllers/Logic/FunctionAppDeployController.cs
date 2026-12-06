using Blocks.Genesis;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// The plan OS keeps for the project's Function App (<c>/api/logic/functionapp/plan</c>). The console calls the
    /// blocks-functions service itself for deploy, rollback, status, live, runs, logs and scans; OS never calls it.
    /// </summary>
    [ApiController]
    [Route("functionapp")]
    public sealed class FunctionAppDeployController(IFunctionAppPlanService plans) : ControllerBase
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

        private static string TenantId() => BlocksContext.GetContext()?.TenantId ?? string.Empty;
    }
}
