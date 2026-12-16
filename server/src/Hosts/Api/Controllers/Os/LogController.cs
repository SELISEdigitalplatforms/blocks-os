using Blocks.Genesis;
using Blocks.Lmt.Models.BlocksServices;
using Blocks.Lmt.Models.Logs;
using Blocks.Lmt.Services.BlocksServices;
using Blocks.Lmt.Services.Logs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics.CodeAnalysis;

namespace Api.Controllers.Os
{
    [ApiController]
    [Route("[controller]/[action]")]
    [SuppressMessage("Major Code Smell", "S6960:Controllers should not have mixed responsibilities", Justification = "Splitting would change controller names, Swagger grouping and operation ids that clients rely on.")]
    public class LogController : ControllerBase
    {
        private readonly ILogService _logService;
        private readonly IBlocksServicesService _blocksServicesService;

        public LogController(
            ILogService logService,
            IBlocksServicesService blocksServicesService)
        {
            _logService = logService;
            _blocksServicesService = blocksServicesService;
        }


        // Log access must use a log-specific scope, not the mail scope it was copy-pasted from.
        // NOTE (multi-tenant deploy): blocks-os::log::gets must be registered in every tenant's
        // permission catalog and granted to the roles currently holding blocks-os::mail::gets
        // (handled by the external IAM seed/grant migration, see #326) so no tenant loses log
        // access when this ships.
        [HttpPost]
        [ProtectedEndPoint("blocks-os::log::gets")]
        public IActionResult GetLogs() => StatusCode(StatusCodes.Status403Forbidden);

        [HttpPost]
        [ProtectedEndPoint("blocks-os::log::gets")]
        public IActionResult GetLogsByDate() => StatusCode(StatusCodes.Status403Forbidden);

        [HttpGet]
        [ProtectedEndPoint("blocks-os::log::gets")]
        public IActionResult Live() => StatusCode(StatusCodes.Status403Forbidden);

        [HttpGet]
        [ProtectedEndPoint("blocks-os::log::gets")]
        public async Task<List<BlocksServiceItem>> GetBlocksServices()
        {
            return await _blocksServicesService.GetBlocksServicesAsync();
        }

    }
}
