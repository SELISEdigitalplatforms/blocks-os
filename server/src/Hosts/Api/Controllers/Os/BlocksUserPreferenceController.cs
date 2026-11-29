using Identifier.DomainService.Preference;
using Identifier.DomainService.Preference.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Os
{
    /// <summary>
    /// The signed-in user's own settings, by key (<see cref="BlocksUserPreferenceKeys"/>), such as the
    /// console sidebar's favourites and app order, so they follow the user across browsers.
    /// </summary>
    /// <remarks>
    /// Deliberately <c>[Authorize]</c> only, with no resource name and no project policy, like
    /// <see cref="PeopleController.GetMyAccess"/>: every action reads or writes the caller's own
    /// rows and no one else's, so there is nothing a grant could add. Routing and response mapping
    /// only; the rules live in <see cref="IBlocksUserPreferenceService"/>.
    /// </remarks>
    [ApiController]
    [Route("UserPreference/[action]")]
    public class BlocksUserPreferenceController : ControllerBase
    {
        private readonly IBlocksUserPreferenceService _service;

        public BlocksUserPreferenceController(IBlocksUserPreferenceService service)
        {
            _service = service;
        }

        /// <summary>The caller's value for a key; <c>value</c> is null when never saved.</summary>
        [HttpGet]
        [Authorize]
        public async Task<IActionResult> Get([FromQuery] GetBlocksUserPreferenceRequest request, CancellationToken cancellationToken)
        {
            var result = await _service.GetAsync(request, cancellationToken);
            return result.IsSuccess ? Ok(result) : BadRequest(result);
        }

        /// <summary>Sets the caller's value for a key, replacing any earlier one.</summary>
        [HttpPost]
        [Authorize]
        public async Task<IActionResult> Save([FromBody] SaveBlocksUserPreferenceRequest request, CancellationToken cancellationToken)
        {
            var result = await _service.SaveAsync(request, cancellationToken);
            return result.IsSuccess ? Ok(result) : BadRequest(result);
        }
    }
}
