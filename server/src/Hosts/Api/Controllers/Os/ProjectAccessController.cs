using Blocks.Genesis;
using Identifier.DomainService.Access;
using Identifier.DomainService.Access.History;
using Identifier.DomainService.Access.Services;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Os
{
    /// <summary>
    /// Environment grants for the owner's screen: what can be granted per environment, and saving what a person holds.
    /// Owner-only, like <c>People/SaveAccessPolicy</c>, whose permission name both endpoints reuse.
    /// </summary>
    [ApiController]
    [Route("[controller]/[action]")]
    public class ProjectAccessController : ControllerBase
    {
        private readonly IProjectAccessService _accessService;

        public ProjectAccessController(IProjectAccessService accessService)
        {
            _accessService = accessService;
        }

        /// <summary>Everything that can be granted in the project's environments, without endpoints.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-os::people::save-access-policy")]
        [ProjectPolicy(OwnerOnly = true)]
        [RootConsoleApi]
        public async Task<IActionResult> Features([FromQuery] GetProjectFeaturesRequest request)
        {
            var result = await _accessService.GetFeaturesAsync(request.ProjectGroupId, HttpContext.RequestAborted);
            return result.IsSuccess ? Ok(result) : BadRequest(result);
        }

        /// <summary>
        /// The project's access history, newest first (SPEC38 §6.3). Owner only: nobody else, also no former owner, reads
        /// it. There is no endpoint that changes or deletes an entry.
        /// </summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-os::people::save-access-policy")]
        [ProjectPolicy(OwnerOnly = true)]
        [RootConsoleApi]
        public async Task<IActionResult> History([FromQuery] GetProjectAccessHistoryRequest request)
        {
            var result = await _accessService.GetHistoryAsync(request, HttpContext.RequestAborted);
            return result.IsSuccess ? Ok(result) : BadRequest(result);
        }

        /// <summary>Replaces a person's project page grants and environment grants; everything is checked first.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-os::people::save-access-policy")]
        [ProjectPolicy(OwnerOnly = true)]
        [RootConsoleApi]
        public async Task<IActionResult> Save([FromBody] SaveProjectAccessRequest request)
        {
            var result = await _accessService.SaveProjectAccessAsync(request, HttpContext.RequestAborted);
            return result.IsSuccess ? Ok(result) : BadRequest(result);
        }
    }
}
