using Blocks.Genesis;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// What OS owns around a deploy of the project's Function App (<c>/api/logic/functionapp/...</c>). The console calls
    /// the blocks-functions service itself for deploy, rollback, status, live, runs, logs and scans; OS never calls it.
    /// </summary>
    [ApiController]
    [Route("functionapp")]
    public sealed class FunctionAppDeployController(IDeployPreparation preparation, IFunctionAppPlanService plans) : ControllerBase
    {
        private const string Read = "blocks-logic::function::read";
        private const string Manage = "blocks-logic::function::manage";

        /// <summary>
        /// Before the console asks the service for a deploy or rollback: issues the tenant logins (once) and writes the
        /// tenant snapshot, which the pods start from. Safe to call again.
        /// </summary>
        [HttpPost("prepare")]
        [ProtectedEndPoint(Manage)]
        public async Task<IActionResult> Prepare()
        {
            await preparation.PrepareAsync(TenantId(), HttpContext.RequestAborted);
            return NoContent();
        }

        /// <summary>The plan OS keeps for the project (null = the service defaults).</summary>
        [HttpGet("plan")]
        [ProtectedEndPoint(Read)]
        public Task<FunctionAppPlan?> GetPlan() => plans.GetAsync(TenantId(), HttpContext.RequestAborted);

        /// <summary>Stores the plan and writes it into the tenant snapshot; the service reads it only from there.</summary>
        [HttpPut("plan")]
        [ProtectedEndPoint(Manage)]
        public Task<FunctionAppPlan> SetPlan([FromBody] FunctionAppPlan plan)
            => plans.SetAsync(TenantId(), BlocksContext.GetContext()?.UserId, plan, HttpContext.RequestAborted);

        private static string TenantId() => BlocksContext.GetContext()?.TenantId ?? string.Empty;
    }
}
