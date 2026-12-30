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

        /// <summary>One row per item; saves and queues nothing. Rows match schedules here only when <paramref name="samePlace"/>.</summary>
        Task<ImportPreview> PreviewAsync(IReadOnlyList<JsonObject> items, IReadOnlyList<MaskedValue> maskedValues, bool samePlace, CancellationToken ct);
    }
}
