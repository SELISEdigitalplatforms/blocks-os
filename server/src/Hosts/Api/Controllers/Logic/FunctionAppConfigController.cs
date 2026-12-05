using Blocks.Genesis;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>One ctx.config entry at a time and the set/not-set status of config keys and secrets (<c>/api/logic/functionapp/...</c>). Never returns secret values.</summary>
    [ApiController]
    [Route("functionapp")]
    public sealed class FunctionAppConfigController(IFunctionAppConfigService config) : ControllerBase
    {
        private const string Read = "blocks-logic::function::read";
        private const string Manage = "blocks-logic::function::manage";

        [HttpPut("settings/config/{key}")]
        [ProtectedEndPoint(Manage)]
        public Task<FunctionAppSettingsView> Set(string key, [FromBody] SetConfigValueRequest request)
            => config.SetAsync(TenantId(), key, request.Value, request.ExpectedVersion, UserId(), HttpContext.RequestAborted);

        [HttpDelete("settings/config/{key}")]
        [ProtectedEndPoint(Manage)]
        public Task<FunctionAppSettingsView> Remove(string key, [FromQuery] long? expectedVersion)
            => config.RemoveAsync(TenantId(), key, expectedVersion, UserId(), HttpContext.RequestAborted);

        /// <summary>Makes the project's old-function workflow step key once (idempotent); the value is never returned.</summary>
        [HttpPost("settings/classic-workflow-key")]
        [ProtectedEndPoint(Manage)]
        public Task<FunctionAppSettingsView> EnsureWorkflowKey()
            => config.EnsureWorkflowKeyAsync(TenantId(), UserId(), HttpContext.RequestAborted);

        /// <summary><c>?names=a,b&amp;secrets=x,y</c> → <c>{ config: { a: { set } }, secrets: { x: { set, reason } } }</c> (reason: ok, missing, notAllowed, duplicate; secrets only).</summary>
        [HttpGet("config-status")]
        [ProtectedEndPoint(Read)]
        public Task<FunctionAppConfigStatus> Status([FromQuery] string? names, [FromQuery] string? secrets)
            => config.GetStatusAsync(TenantId(), names, secrets, HttpContext.RequestAborted);

        private static string TenantId() => BlocksContext.GetContext()?.TenantId ?? string.Empty;
        private static string? UserId() => BlocksContext.GetContext()?.UserId;
    }
}
