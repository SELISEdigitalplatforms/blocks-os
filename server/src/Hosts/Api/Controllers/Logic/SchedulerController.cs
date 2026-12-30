using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Jobs;
using Blocks.DataTransfer.Mvc;
using Blocks.Genesis;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Scheduler.DomainService.Dtos.Requests;
using Scheduler.DomainService.Dtos.Responses;
using Scheduler.DomainService.Services;
using Scheduler.DomainService.Transfer;

namespace Api.Controllers.Logic
{
    /// <summary>Scheduled-job management, routed as <c>/api/Scheduler/{action}</c>.</summary>
    [ApiController]
    [Route("[controller]/[action]")]
    public class SchedulerController : ControllerBase
    {
        private readonly IScheduleService _scheduleService;

        /// <summary>Takes the schedule service.</summary>
        public SchedulerController(IScheduleService scheduleService)
        {
            _scheduleService = scheduleService;
        }

        /// <summary>
        /// Creates a schedule.
        /// </summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::scheduler::manage")]
        public async Task<BaseMutationResponse> CreateSchedule([FromBody] CreateScheduleRequestDto request)
        {
            return await _scheduleService.CreateScheduleAsync(request);
        }

        /// <summary>
        /// Updates an existing schedule.
        /// </summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::scheduler::manage")]
        public async Task<BaseMutationResponse> UpdateSchedule([FromBody] UpdateScheduleRequestDto request)
        {
            return await _scheduleService.UpdateScheduleAsync(request);
        }

        /// <summary>
        /// Permanently deletes a schedule.
        /// </summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::scheduler::manage")]
        public async Task<BaseResponse> DeleteSchedule([FromBody] DeleteScheduleRequestDto request)
        {
            return await _scheduleService.DeleteScheduleAsync(request);
        }

        /// <summary>
        /// Get schedules.
        /// </summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::scheduler::read")]
        public async Task<GetSchedulesResponseDto> GetSchedules([FromBody] GetSchedulesRequestDto request)
        {
            return await _scheduleService.GetSchedulesAsync(request);
        }

        /// <summary>
        /// The next fires of a cron in a time zone (and date window), for the schedule form. No database access.
        /// </summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::scheduler::read")]
        public async Task<PreviewScheduleRunsResponseDto> PreviewScheduleRuns([FromBody] PreviewScheduleRunsRequestDto request)
        {
            return await _scheduleService.PreviewScheduleRunsAsync(request);
        }

        /// <summary>
        /// <c>POST</c> — starts a background export of the selected (<c>itemIds</c>) or all Application schedules the caller
        /// may see (story #258). Signed-in users only, no named permission (Rule 12). Errors answer <c>{ code, values }</c>.
        /// </summary>
        [HttpPost]
        [Authorize]
        [DataTransferErrorFilter]
        [DataTransferRequestSizeLimit]
        public Task<IActionResult> StartScheduleExport([FromBody] StartScheduleExportRequestDto? request, [FromServices] IScheduleTransferService transferService, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(transferService);
            return TransferResultAsync(transferService.StartExportAsync(request, ct));
        }

        /// <summary>
        /// <c>POST</c> — retired: the file is uploaded to Storage (<see cref="ScheduleImportUploadUrl"/>) and read from there.
        /// Always 400 <c>PREVIEW_REQUIRED</c>; nothing is read.
        /// </summary>
        // Retired action, always 400, changes no state: antiforgery does not apply (#304 Q1).
        [HttpPost] // nosemgrep: csharp.dotnet.security.mvc-missing-antiforgery.mvc-missing-antiforgery
        [Authorize]
        [DataTransferErrorFilter]
        public IActionResult ReadScheduleImportFile() =>
            throw new DataTransferException(ScheduleTransferCodes.PreviewRequired, StatusCodes.Status400BadRequest);

        /// <summary><c>POST</c> — a Private upload of a schedule file in Cloud &gt; Default &gt; Schedule; 413 above the limit.</summary>
        [HttpPost]
        [Authorize]
        [DataTransferErrorFilter]
        [DataTransferRequestSizeLimit]
        public Task<IActionResult> ScheduleImportUploadUrl([FromBody] TransferUploadRequest? request, [FromServices] ITransferImportService importService, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(importService);
            return TransferResultAsync(importService.CreateUploadAsync(TransferAreas.Scheduler, request, ct));
        }

        /// <summary><c>POST</c> — reads the uploaded file: one row per item, with warnings, needed secrets and Keep + Check fields; saves nothing.</summary>
        [HttpPost]
        [Authorize]
        [DataTransferErrorFilter]
        [DataTransferRequestSizeLimit]
        public Task<IActionResult> PreviewScheduleImport([FromBody] TransferPreviewRequest? request, [FromServices] ITransferImportService importService, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(importService);
            return TransferResultAsync(importService.PreviewAsync(TransferAreas.Scheduler, request, ct));
        }

        /// <summary>
        /// <c>POST</c> — queues the import job with the user's choices: 409 when the file or a chosen schedule changed since
        /// the preview. The job checks every row again.
        /// </summary>
        [HttpPost]
        [Authorize]
        [DataTransferErrorFilter]
        [DataTransferRequestSizeLimit]
        public Task<IActionResult> ApplyScheduleImport([FromBody] TransferApplyRequest? request, [FromServices] ITransferImportService importService, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(importService);
            return TransferResultAsync(importService.StartApplyAsync(TransferAreas.Scheduler, request, ct));
        }

        /// <summary>A transfer answer in S1's wire JSON (camelCase, nulls left out, UTC dates).</summary>
        private static async Task<IActionResult> TransferResultAsync<T>(Task<T> answer) =>
            new JsonResult(await answer.ConfigureAwait(false), DataTransferJson.Options);
    }
}
