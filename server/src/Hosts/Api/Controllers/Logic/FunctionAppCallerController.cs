using Blocks.Genesis;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Proxy.DomainService.Access;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// Asked by function code with the caller's own token (<c>/api/logic/functionapp/caller/...</c>): any signed-in user
    /// of the project, no named permission, because the callers of a function are the project's users.
    /// </summary>
    [ApiController]
    [Route("functionapp/caller")]
    public sealed class FunctionAppCallerController(ICallerRolePermissions rolePermissions) : ControllerBase
    {
        /// <summary>
        /// Which of the asked permissions (at most 50) the caller's roles grant in its organization: the role grants old
        /// functions' permission rules counted. Only the caller's own roles are read.
        /// </summary>
        [HttpPost("role-permissions")]
        [Authorize]
        public Task<CallerRolePermissionsView> RolePermissions([FromBody] CallerRolePermissionsRequest request)
            => rolePermissions.GrantedAsync(BlocksContext.GetContext(), request.Permissions, HttpContext.RequestAborted);
    }

    /// <summary>The permissions a function rule asks for.</summary>
    public sealed record CallerRolePermissionsRequest(IReadOnlyList<string>? Permissions);
}
