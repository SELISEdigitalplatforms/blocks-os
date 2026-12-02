using Blocks.Genesis;
using Identifier.DomainService.PlatformAdmin;
using Identifier.DomainService.PlatformAdmin.Access;
using Identifier.DomainService.PlatformAdmin.Tenants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Os;

/// <summary>
/// Every tenant of the platform, for the platform admin. The class-level policy (impersonated into the root tenant)
/// covers every action, and each action adds its own root-only permission; both must pass.
/// </summary>
[ApiController]
[Route("[controller]/[action]")]
[Authorize(Policy = PlatformAdminPolicy.Name)]
public sealed class PlatformAdminTenantsController(IPlatformTenantService tenantService) : ControllerBase
{
    [HttpGet]
    [ProtectedEndPoint(PlatformAdminPermissions.ReadTenants)]
    public async Task<ActionResult<GetPlatformTenantsResponse>> List([FromQuery] GetPlatformTenantsRequest request, CancellationToken cancellationToken)
    {
        var response = await tenantService.GetTenantsAsync(request, cancellationToken).ConfigureAwait(false);
        return response.IsSuccess ? Ok(response) : BadRequest(response);
    }
}
