using Blocks.Genesis;
using Functions.DomainService.TenantApp.Access;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// The "Who can call" panel of a private function with <c>access.resource</c>
    /// (<c>/api/logic/functionapp/functions/{functionId}/access/...</c>): read-only; roles change through IAM's own API.
    /// </summary>
    [ApiController]
    [Route("functionapp/functions/{functionId}/access")]
    public sealed class FunctionAppAccessController(IFunctionAccessQueryService access) : ControllerBase
    {
        private const string Read = "blocks-logic::function::read";

        [HttpGet]
        [ProtectedEndPoint(Read)]
        public Task<FunctionAccessPanelView> Get(string functionId, [FromQuery] string? organizationId)
            => access.GetAsync(TenantId(), UserId(), functionId, organizationId, HttpContext.RequestAborted);

        [HttpGet("roles")]
        [ProtectedEndPoint(Read)]
        public Task<AccessPage<AccessRoleView>> Roles(string functionId, [FromQuery] string? organizationId, [FromQuery] string? search, [FromQuery] int page = 0, [FromQuery] int pageSize = 20)
            => access.SearchRolesAsync(TenantId(), UserId(), new FunctionAccessQuery(functionId, organizationId, search, page, pageSize), HttpContext.RequestAborted);

        [HttpGet("users")]
        [ProtectedEndPoint(Read)]
        public Task<AccessPage<AccessUserView>> Users(string functionId, [FromQuery] string? organizationId, [FromQuery] string? search, [FromQuery] int page = 0, [FromQuery] int pageSize = 20)
            => access.SearchUsersAsync(TenantId(), UserId(), new FunctionAccessQuery(functionId, organizationId, search, page, pageSize), HttpContext.RequestAborted);

        private static string TenantId() => BlocksContext.GetContext()?.TenantId ?? string.Empty;
        private static string UserId() => BlocksContext.GetContext()?.UserId ?? string.Empty;
    }
}
