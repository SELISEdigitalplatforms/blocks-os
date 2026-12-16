using Blocks.Genesis;
using Blocks.Lmt.Models.BlocksServices;
using Blocks.Lmt.Models.Trace;
using Blocks.Lmt.Services.BlocksServices;
using Blocks.Lmt.Services.Trace;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics.CodeAnalysis;

namespace Api.Controllers.Os
{

    [ApiController]
    [Route("[controller]/[action]")]
    [SuppressMessage("Major Code Smell", "S6960:Controllers should not have mixed responsibilities", Justification = "Splitting would change controller names, Swagger grouping and operation ids that clients rely on.")]
    public class TraceController : ControllerBase
    {
        private readonly ITraceService _traceService;
  private readonly IBlocksServicesService _blocksServicesService;

  public TraceController (ITraceService traceService, IBlocksServicesService blocksServicesService)
        {
            _traceService = traceService;
            _blocksServicesService = blocksServicesService;
        }


        [HttpPost]
        [ProtectedEndPoint("blocks-os::trace::gets")]
        public IActionResult GetTraces() => StatusCode(StatusCodes.Status403Forbidden);

        [HttpGet]
        [ProtectedEndPoint("blocks-os::trace::gets")]
        public IActionResult GetTrace() => StatusCode(StatusCodes.Status403Forbidden);

        [HttpPost]
        [ProtectedEndPoint("blocks-os::trace::get-analytics")]
        public async Task<object> GetOperationalAnalytics([FromBody] GetApiAnalyticsRequest request)
        {
            return await _traceService.GetOperationalAnalytics(request);
        }

        [HttpPost]
        [ProtectedEndPoint("blocks-os::trace::get-analytics")]
        public async Task<object> GetServiceAnalytics([FromBody] GetHttpStatusAnalyticsRequest request)
        {
            return await _traceService.GetServiceAnalytics(request);
        }

        [HttpGet]
        [ProtectedEndPoint("blocks-os::trace::gets")]
        public async Task<List<BlocksServiceItem>> GetBlocksServices ( )
        {
         return await _blocksServicesService.GetBlocksServicesAsync();
        }

     }
}
