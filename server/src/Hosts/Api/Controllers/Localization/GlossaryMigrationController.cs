using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Utilities;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Localization
{
    [ApiController]
    [Route("Glossary/[action]")]

    public class GlossaryMigrationController : ControllerBase
    {
        private readonly IGlossaryMigrationService _glossaryMigrationService;

        public GlossaryMigrationController(IGlossaryMigrationService glossaryMigrationService)
        {
            _glossaryMigrationService = glossaryMigrationService;
        }

        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::glossary::migrate")]
        public async Task<IActionResult> Migrate([FromQuery] bool dryRun = true)
        {
            return Ok(await _glossaryMigrationService.MigrateAsync(dryRun));
        }
    }
}
