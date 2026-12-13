using System.Text.Json.Nodes;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Microsoft.AspNetCore.Http;
using Scheduler.DomainService.Dtos.Requests;

namespace Scheduler.DomainService.Transfer
{
    /// <summary>
    /// The request side of schedule export and import (spec #285 6.3-6.6). None of these writes a schedule; only the apply
    /// job (<see cref="ScheduleImportApplyHandler"/>) does. Request errors are S1 <c>DataTransferException</c>s.
    /// </summary>
    public interface IScheduleTransferService
    {
        /// <summary>Checks the selection against what the caller may see, then starts the export job.</summary>
        Task<DataTransferJobStarted> StartExportAsync(StartScheduleExportRequestDto? request, CancellationToken ct);

        /// <summary>Reads and checks a schedule file once; saves nothing.</summary>
        Task<UnwrappedEnvelope> ReadAsync(IFormFile? file, CancellationToken ct);

        /// <summary>One row per item; saves and queues nothing.</summary>
        Task<ImportPreview> PreviewAsync(IReadOnlyList<JsonObject> items, IReadOnlyList<MaskedValue> maskedValues, CancellationToken ct);

        /// <summary>Checks the item count and the row keys, then starts the apply job; reads no schedule.</summary>
        Task<DataTransferJobStarted> StartApplyAsync(ImportApplyRequest<JsonObject>? request, CancellationToken ct);
    }
}
