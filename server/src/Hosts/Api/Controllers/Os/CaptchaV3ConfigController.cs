using Api.Composition.Os;
using Blocks.Genesis;
using Configuration.DomainService.Captcha.V3;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Os;

/// <summary>
/// The reCAPTCHA v3 settings of the signed-in environment (blocks-os#653, spec §6.2): one set per environment, so no
/// action takes an ID, and the environment comes from the signed-in context only. Routing and mapping only; every rule
/// lives in <see cref="ICaptchaV3ConfigService"/>. No action returns a secret value. The actions have no route name,
/// so API Verification never applies to them.
/// </summary>
[ApiController]
[Route("captcha-v3")]
[CaptchaRequiredByApiRulesFilter]
public class CaptchaV3ConfigController(ICaptchaV3ConfigService service) : ControllerBase
{
    [HttpGet("get")]
    [ProtectedEndPoint("blocks-os::secret-config::get")]
    public async Task<ActionResult<CaptchaV3ConfigResult>> Get(CancellationToken cancellationToken)
    {
        var result = await service.GetAsync(cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpPost("save")]
    [ProtectedEndPoint("blocks-os::secret-config::save")]
    public async Task<ActionResult<CaptchaV3ConfigResult>> Save([FromBody] SaveCaptchaV3ConfigRequest request, CancellationToken cancellationToken) =>
        this.ToActionResult(await service.SaveAsync(request, cancellationToken));

    [HttpDelete("delete")]
    [ProtectedEndPoint("blocks-os::secret-config::delete")]
    public async Task<BaseResponse> Delete(CancellationToken cancellationToken)
    {
        await service.DeleteAsync(cancellationToken);
        return new BaseResponse { IsSuccess = true };
    }
}
