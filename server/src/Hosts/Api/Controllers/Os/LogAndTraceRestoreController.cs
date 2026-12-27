using Blocks.Genesis;
using Blocks.Lmt.Models.ArchiveAndDelete;
using Blocks.Lmt.Models.ColdRestore;
using Blocks.Lmt.Models.Logs;
using Blocks.Lmt.Models.Trace;
using Blocks.Lmt.Services.ColdRestore;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics.CodeAnalysis;

namespace Api.Controllers.Os
{
    [ApiController]
    [Route("[controller]/[action]")]
    [SuppressMessage("Major Code Smell", "S6960:Controllers should not have mixed responsibilities", Justification = "Splitting would change controller names, Swagger grouping and operation ids that clients rely on.")]
    public class LogAndTraceRestoreController : ControllerBase
    {
        private readonly ILogTraceRestoreService _logTraceRestoreService;
        private readonly IArchiveRestoreService _archiveRestoreService;

        public LogAndTraceRestoreController(
            ILogTraceRestoreService logTraceRestoreService,
            IArchiveRestoreService archiveRestoreService)
        {
            _logTraceRestoreService = logTraceRestoreService;
            _archiveRestoreService = archiveRestoreService;
        }

        [HttpPost]
        [ProtectedEndPoint("blocks-os::lmt-restore::start-cold")]
        public async Task<StartColdRestoreResponse> StartColdRestoreProcess([FromBody] StartColdRestoreRequest request)
        {
            return await _logTraceRestoreService.StartRestoreAsync(request);
        }

        [HttpPost]
        [ProtectedEndPoint("blocks-os::lmt-restore::start-archive")]
        public async Task<StartArchiveRestoreResponse> StartArchiveRestoreProcess([FromBody] StartArchiveRestoreRequest request)
        {
            return await _archiveRestoreService.StartArchiveRestoreAsync(request);
        }

        [HttpGet]
        [ProtectedEndPoint("blocks-os::lmt-restore::status")]
        public async Task<GetColdRestoreStatusResponse> Status([FromQuery] GetColdRestoreStatusRequest request)
        {
            return await _logTraceRestoreService.GetStatusAsync(request);
        }

        /// <summary>
        /// Cancels an unfinished cold or archive restore and discards whatever it had restored so
        /// far, freeing the user to request a different range straight away.
        /// </summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-os::lmt-restore::cancel")]
        public async Task<CancelRestoreResponse> CancelRestoreProcess([FromBody] CancelRestoreRequest request)
        {
            return await _logTraceRestoreService.CancelRestoreAsync(request);
        }

        [HttpPost]
        [ProtectedEndPoint("blocks-os::lmt-restore::get-traces")]
        public async Task<BaseQueryListResponse<IQueryable<SingleTraceProjection>>> GetRestoredTraces([FromBody] GetRestoredTracesRequest request)
        {
            return await _logTraceRestoreService.GetRestoredTracesAsync(request);
        }

        [HttpPost]
        [ProtectedEndPoint("blocks-os::lmt-restore::get-logs")]
        public async Task<GetLogsResponse> GetRestoredLogs([FromBody] GetRestoredLogsRequest request)
        {
            return await _logTraceRestoreService.GetRestoredLogsAsync(request);
        }

        [HttpGet]
        [ProtectedEndPoint("blocks-os::lmt-restore::get-trace")]
        public async Task<BaseQueryListResponse<IQueryable<SingleTraceProjection>>> GetRestoredTrace([FromQuery] GetRestoredTraceRequest request)
        {
            return await _logTraceRestoreService.GetRestoredTraceAsync(request);
        }

        [HttpPost]
        [ProtectedEndPoint("blocks-os::lmt-restore::get-logs-by-trace")]
        public async Task<GetLogsResponse> GetRestoredLogsByTrace([FromBody] GetRestoredLogsByTraceRequest request)
        {
            return await _logTraceRestoreService.GetRestoredLogsByTraceAsync(request);
        }

        /// <summary>
        /// Disabled. The download zips the archived parquet files exactly as stored, so nothing in them can be masked:
        /// trace attributes carry IdP session ids (the Redis "Key" of every service's revoked_session/org_switched
        /// check, the security context) that the other read paths now mask. Answer 403 until an export that masks
        /// exists; <c>ILogTraceRestoreService.BuildParquetDownloadAsync</c> is kept for that.
        /// </summary>
        // Disabled action, always 403, changes no state: antiforgery does not apply.
        [HttpPost] // nosemgrep: csharp.dotnet.security.mvc-missing-antiforgery.mvc-missing-antiforgery
        [ProtectedEndPoint("blocks-os::lmt-restore::download-parquet")]
        public IActionResult DownloadParquet() =>
            StatusCode(StatusCodes.Status403Forbidden, new { error = "parquet_download_disabled" });

        [HttpPost]
        [ProtectedEndPoint("blocks-os::lmt-restore::download-json")]
        public async Task<IActionResult> DownloadJson([FromBody] DownloadColdRestoreJsonRequest request)
        {
            var result = await _logTraceRestoreService.BuildJsonDownloadAsync(request);
            return File(result.Content, result.ContentType, result.FileName);
        }

        [HttpGet]
        [ProtectedEndPoint("blocks-os::lmt-restore::get-request-id")]
        public async Task<GetLatestColdRestoreRequestIdResponse> GetRequestId([FromQuery] GetLatestColdRestoreRequestIdRequest request)
        {
            return await _logTraceRestoreService.GetLatestRequestIdAsync(request);
        }

        [HttpGet]
        [ProtectedEndPoint("blocks-os::lmt-restore::get-hot-data-retention")]
        public async Task<GetHotDataUploadToBlobInDays> GetHotDataBlobUploadInDays()
        {
            return await _logTraceRestoreService.GetHotDataRetentionPeriodInDays();
        }
    }
}
