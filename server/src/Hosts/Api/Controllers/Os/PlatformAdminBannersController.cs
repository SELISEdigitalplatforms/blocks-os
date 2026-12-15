using Blocks.Genesis;
using Identifier.DomainService.PlatformAdmin;
using Identifier.DomainService.PlatformAdmin.Access;
using Identifier.DomainService.PlatformAdmin.Banners;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Os;

/// <summary>
/// The platform admin's banners. The class-level policy (impersonated into the root tenant) covers every action, and
/// each action adds the root-only manage-banners permission; both must pass. Status codes: 200, 400 (a broken rule or
/// the 100-banner cap), 404 (unknown id), 409 (a stale version, or a reorder that no longer names every banner).
/// </summary>
[ApiController]
[Route("[controller]/[action]")]
[Authorize(Policy = PlatformAdminPolicy.Name)]
public sealed class PlatformAdminBannersController(IPlatformBannerService bannerService) : ControllerBase
{
    [HttpGet]
    [ProtectedEndPoint(PlatformAdminPermissions.ManageBanners)]
    public async Task<ActionResult<GetPlatformBannersResponse>> List(CancellationToken cancellationToken) =>
        Ok(await bannerService.ListAsync(cancellationToken).ConfigureAwait(false));

    [HttpGet]
    [ProtectedEndPoint(PlatformAdminPermissions.ManageBanners)]
    public async Task<ActionResult<PlatformBannerResponse>> Get([FromQuery] string? id, CancellationToken cancellationToken) =>
        ToResult(await bannerService.GetAsync(id, cancellationToken).ConfigureAwait(false));

    [HttpPost]
    [ProtectedEndPoint(PlatformAdminPermissions.ManageBanners)]
    public async Task<ActionResult<PlatformBannerResponse>> Save([FromBody] SavePlatformBannerRequest request, CancellationToken cancellationToken) =>
        ToResult(await bannerService.SaveAsync(request, cancellationToken).ConfigureAwait(false));

    [HttpDelete]
    [ProtectedEndPoint(PlatformAdminPermissions.ManageBanners)]
    public async Task<ActionResult<PlatformBannerCommandResponse>> Delete([FromQuery] string? id, CancellationToken cancellationToken) =>
        ToResult(await bannerService.DeleteAsync(id, cancellationToken).ConfigureAwait(false));

    [HttpPost]
    [ProtectedEndPoint(PlatformAdminPermissions.ManageBanners)]
    public async Task<ActionResult<PlatformBannerCommandResponse>> Reorder([FromBody] ReorderPlatformBannersRequest request, CancellationToken cancellationToken) =>
        ToResult(await bannerService.ReorderAsync(request, cancellationToken).ConfigureAwait(false));

    private ObjectResult ToResult(PlatformBannerCommandResponse response) => response.Outcome switch
    {
        PlatformBannerOutcome.Ok => Ok(response),
        PlatformBannerOutcome.NotFound => NotFound(response),
        PlatformBannerOutcome.Conflict => Conflict(response),
        _ => BadRequest(response),
    };
}
