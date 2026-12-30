using Identifier.DomainService.PlatformAdmin.Banners;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Blocks.Genesis;

namespace Api.Controllers.Os;

/// <summary>
/// The live platform banners every app shows its users. Any signed-in caller of any tenant may ask: no permission and
/// no platform admin policy, because every user of every app sees the banners. The answer holds only what a user
/// needs (no name, targeting, dates or audit field).
/// </summary>
[ApiController]
[Route("[controller]/[action]")]
[Authorize]
public sealed class PlatformBannersController(IActivePlatformBannerService activeBanners) : ControllerBase
{
    [HttpGet]
    [RootConsoleApi]
    public async Task<ActionResult<GetActivePlatformBannersResponse>> GetActive([FromQuery] string? service, CancellationToken cancellationToken)
    {
        var response = await activeBanners.GetActiveAsync(service, cancellationToken).ConfigureAwait(false);
        return response.IsSuccess ? Ok(response) : BadRequest(response);
    }
}
