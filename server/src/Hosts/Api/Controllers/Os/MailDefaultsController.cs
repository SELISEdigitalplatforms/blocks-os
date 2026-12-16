using Blocks.Genesis;
using Configuration.DomainService.Mail.RequestModel;
using Configuration.DomainService.Mail.Services;
using Identifier.DomainService.PlatformAdmin.Access;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Os
{
    /// <summary>
    /// <c>POST Mail/SetProjectFallback</c>: makes a Default organization mail configuration the project default
    /// (the one every organization without a default of its own sends through, before the platform default), or
    /// stops it being one. <c>POST Mail/SetOrganizationDefaults</c>: picks the organizations that use a Default
    /// organization configuration as their organization default while they have none of their own.
    /// </summary>
    /// <remarks>
    /// Served under the Mail route like the other mail configuration actions, but kept out of
    /// <see cref="MailController"/>, which already carries three responsibilities and is flagged for it. A caller
    /// confined to an organization gets 403 from the organization filter.
    /// </remarks>
    [ApiController]
    [RootTenantGuard]
    [Route("Mail/[action]")]
    public class MailDefaultsController : ControllerBase
    {
        private readonly IMailConfigurationService _mailConfigurationService;

        public MailDefaultsController(IMailConfigurationService mailConfigurationService)
        {
            _mailConfigurationService = mailConfigurationService;
        }

        /// <summary>Field errors are HTTP 400 with <c>errors.ConfigurationId</c> or <c>errors.IsProjectFallback</c>.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-os::mail::save")]
        public async Task<IActionResult> SetProjectFallback([FromBody] SetProjectFallbackRequest request)
        {
            var result = await _mailConfigurationService.SetProjectFallbackAsync(request);
            return result.Outcome == MailConfigurationOutcome.Success ? Ok(result.Response) : BadRequest(result.Response);
        }

        /// <summary>
        /// Field errors are HTTP 400 with <c>errors.ConfigurationId</c>, <c>errors.Organizations</c> or
        /// <c>errors.Add</c>; nothing is written then.
        /// </summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-os::mail::save")]
        public async Task<IActionResult> SetOrganizationDefaults([FromBody] SetOrganizationDefaultsRequest request)
        {
            var result = await _mailConfigurationService.SetOrganizationDefaultsAsync(request);
            return result.Outcome == MailConfigurationOutcome.Success ? Ok(result.Response) : BadRequest(result.Response);
        }
    }
}
