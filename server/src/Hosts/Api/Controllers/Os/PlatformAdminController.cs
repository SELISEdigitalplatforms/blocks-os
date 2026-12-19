using Identifier.DomainService.PlatformAdmin;
using Identifier.DomainService.PlatformAdmin.Access;
using Identifier.DomainService.PlatformAdmin.Tenants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Os;

/// <summary>
/// Tells the console whether to show the platform admin menu. Any signed-in caller may ask; the answer comes from the
/// same check the platform admin endpoints enforce (<see cref="IPlatformAdminAccess"/>), so the menu and the API cannot
/// disagree. Showing the menu grants nothing: every platform admin endpoint checks again.
/// </summary>
[ApiController]
[Route("[controller]/[action]")]
[Authorize]
public sealed class PlatformAdminController(IPlatformAdminAccess access) : ControllerBase
{
    [HttpGet]
    public async Task<PlatformAdminAccessResponse> Me(CancellationToken cancellationToken)
    {
        var isPlatformAdmin = access.Evaluate() == PlatformAdminAccessOutcome.Allowed;
        return new PlatformAdminAccessResponse
        {
            IsSuccess = true,
            IsPlatformAdmin = isPlatformAdmin,
            CanReadTenants = isPlatformAdmin
                && await access.HasPermissionAsync(PlatformAdminPermissions.ReadTenants, cancellationToken).ConfigureAwait(false),
            CanRenewCertificates = isPlatformAdmin
                && await access.HasPermissionAsync(PlatformAdminPermissions.RenewTenantCertificates, cancellationToken).ConfigureAwait(false),
            CanManageBanners = isPlatformAdmin
                && await access.HasPermissionAsync(PlatformAdminPermissions.ManageBanners, cancellationToken).ConfigureAwait(false),
        };
    }
}
