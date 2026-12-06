using Blocks.Genesis;
using Functions.DomainService.TenantApp.RunGrants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// Run grants held by function code with the caller's own token (<c>/api/logic/functionapp/caller/run-grants</c>):
    /// any signed-in user of the project. Later attempts of that run get a fresh token of this caller only through the
    /// blocks-functions service (never through this API). At most 2 hours, released when the run ends.
    /// </summary>
    [ApiController]
    [Route("functionapp/caller/run-grants")]
    public sealed class FunctionAppCallerRunGrantController(IRunGrantService runGrants) : ControllerBase
    {
        [HttpPost]
        [Authorize]
        public Task<RunGrantHeldView> Hold([FromBody] RunGrantHoldRequest request)
            => runGrants.HoldAsync(BlocksContext.GetContext(), RunGrantCallerVersion.From(User, BlocksContext.GetContext()), request, HttpContext.RequestAborted);

        /// <summary>Whether run grants are on, and their limits.</summary>
        [HttpGet]
        [Authorize]
        public RunGrantStatusView Status() => runGrants.Status();
    }
}
