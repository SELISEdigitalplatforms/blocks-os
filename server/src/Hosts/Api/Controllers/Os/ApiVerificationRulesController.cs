using Blocks.Genesis;
using Configuration.DomainService.ApiVerification;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Os;

/// <summary>
/// API Verification rules (spec §6.4): which named APIs need a captcha, an MFA code or both. Rules live in the
/// environment of the signed-in context; nothing in a request chooses another environment. These actions have no
/// route name, so the shared check never applies to them.
/// </summary>
[ApiController]
[Route("api-verification-rules")]
public class ApiVerificationRulesController : ControllerBase
{
    private readonly IApiVerificationService _service;

    public ApiVerificationRulesController(IApiVerificationService service)
    {
        _service = service;
    }

    [HttpGet("list")]
    [ProtectedEndPoint("blocks-os::api-verification::view")]
    public Task<ApiVerificationListResult> List(CancellationToken cancellationToken) =>
        _service.ListAsync(cancellationToken);

    [HttpGet("get")]
    [ProtectedEndPoint("blocks-os::api-verification::view")]
    public async Task<ActionResult<ApiVerificationItem>> Get([FromQuery] string? apiName, CancellationToken cancellationToken) =>
        this.ToActionResult(await _service.GetAsync(apiName, cancellationToken));

    [HttpPost("save")]
    [ProtectedEndPoint("blocks-os::api-verification::save")]
    public async Task<ActionResult<ApiVerificationItem>> Save([FromBody] SaveApiVerificationRuleRequest request, CancellationToken cancellationToken) =>
        this.ToActionResult(await _service.SaveAsync(request, cancellationToken));

    [HttpPost("delete")]
    [ProtectedEndPoint("blocks-os::api-verification::delete")]
    public async Task<ActionResult<BaseResponse>> Delete([FromBody] DeleteApiVerificationRuleRequest request, CancellationToken cancellationToken)
    {
        var outcome = await _service.DeleteAsync(request, cancellationToken);
        return outcome.IsOk
            ? Ok(new BaseResponse { IsSuccess = true })
            : this.ToActionResult(outcome).Result!;
    }
}
