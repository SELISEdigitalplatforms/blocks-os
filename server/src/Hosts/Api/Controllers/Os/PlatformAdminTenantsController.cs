using Blocks.Genesis;
using Identifier.DomainService.PlatformAdmin;
using Identifier.DomainService.PlatformAdmin.Access;
using Identifier.DomainService.PlatformAdmin.Certificates;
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
public sealed class PlatformAdminTenantsController(
    IPlatformTenantService tenantService,
    ITenantCertificateRenewalService certificateRenewalService) : ControllerBase
{
    [HttpGet]
    [ProtectedEndPoint(PlatformAdminPermissions.ReadTenants)]
    public async Task<ActionResult<GetPlatformTenantsResponse>> List([FromQuery] GetPlatformTenantsRequest request, CancellationToken cancellationToken)
    {
        var response = await tenantService.GetTenantsAsync(request, cancellationToken).ConfigureAwait(false);
        return response.IsSuccess ? Ok(response) : BadRequest(response);
    }

    /// <summary>
    /// Issues the tenant a new token signing certificate. Access tokens signed with the old key stop validating, so the
    /// tenant's signed-in users are moved to new tokens on their next refresh.
    /// </summary>
    [HttpPost]
    [ProtectedEndPoint(PlatformAdminPermissions.RenewTenantCertificates)]
    public async Task<ActionResult<RenewTenantCertificateResponse>> RenewCertificate([FromBody] RenewTenantCertificateRequest request, CancellationToken cancellationToken)
    {
        var response = await certificateRenewalService.RenewAsync(request, cancellationToken).ConfigureAwait(false);
        return response.IsSuccess ? Ok(response) : BadRequest(response);
    }
}
