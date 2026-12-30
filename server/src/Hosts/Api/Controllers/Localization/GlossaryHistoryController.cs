using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Shared;
using Localization.DomainService.Utilities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Localization
{
    /// <summary>The glossary history (SPEC40): <c>GET Glossary/History</c> and <c>POST Glossary/Restore</c>.</summary>
    [ApiController]
    [Route("Glossary/[action]")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Maintainability", "CA1515:Consider making public types internal", Justification = "MVC discovers only public controllers.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "Action names are the routes Glossary/History and Glossary/Restore.")]
    public class GlossaryHistoryController : ControllerBase
    {
        private readonly IGlossaryHistoryService _glossaryHistoryService;

        public GlossaryHistoryController(IGlossaryHistoryService glossaryHistoryService)
        {
            _glossaryHistoryService = glossaryHistoryService;
        }

        /// <summary>The history of one term (GlossaryId) or of the whole project, newest first. Same gate as <c>Glossary/Get</c>.</summary>
        [HttpGet]
        [Authorize]
        public async Task<IActionResult> History([FromQuery] GetGlossaryHistoryRequest request)
        {
            request ??= new GetGlossaryHistoryRequest();
            var errors = request.Validate(out var query);
            if (errors.Count > 0 || query == null)
                return BadRequest(new BaseMutationResponse { IsSuccess = false, Errors = errors });

            return Ok(await _glossaryHistoryService.GetHistoryAsync(query).ConfigureAwait(false));
        }

        /// <summary>Restores a term to the after state of a history entry (scope and modules stay as they are now).</summary>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::glossary::save")]
        public async Task<IActionResult> Restore([FromBody] RestoreGlossaryRequest request)
        {
            var result = await _glossaryHistoryService.RestoreAsync(request ?? new RestoreGlossaryRequest()).ConfigureAwait(false);
            var body = new BaseMutationResponse { IsSuccess = false, Errors = result.Errors.ToDictionary(e => e.Key, e => e.Value) };
            return result.Outcome switch
            {
                RestoreGlossaryOutcome.Restored => Ok(new ApiResponse()),
                RestoreGlossaryOutcome.NotFound => NotFound(body),
                _ => BadRequest(body)
            };
        }
    }
}
