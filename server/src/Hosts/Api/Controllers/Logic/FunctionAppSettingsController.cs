using Blocks.Genesis;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// Project-wide Function App settings (<c>/api/logic/functionapp/settings/...</c>): ctx.config, readable secret
    /// names, paused functions and login rotation.
    /// </summary>
    [ApiController]
    [Route("functionapp/settings")]
    public sealed class FunctionAppSettingsController(IFunctionAppSettingsService settings) : ControllerBase
    {
        private const string Read = "blocks-logic::function::read";
        private const string Manage = "blocks-logic::function::manage";

        [HttpGet]
        [ProtectedEndPoint(Read)]
        public Task<FunctionAppSettingsView> Get() => settings.GetAsync(TenantId(), HttpContext.RequestAborted);

        [HttpPut]
        [ProtectedEndPoint(Manage)]
        public Task<FunctionAppSettingsView> Update([FromBody] UpdateFunctionAppSettingsRequest request)
            => settings.UpdateAsync(TenantId(), new FunctionAppSettingsChange(request.Config, request.SecretNames, request.PausedFunctions, request.WebSocketsEnabled, request.WorkflowStepEnabled), UserId(), HttpContext.RequestAborted);

        [HttpPost("logins/rotate")]
        [ProtectedEndPoint(Manage)]
        public async Task<IActionResult> RotateLogins()
        {
            await settings.RotateLoginsAsync(TenantId(), UserId(), HttpContext.RequestAborted);
            return NoContent();
        }

        private static string TenantId() => BlocksContext.GetContext()?.TenantId ?? string.Empty;
        private static string? UserId() => BlocksContext.GetContext()?.UserId;
    }
}
