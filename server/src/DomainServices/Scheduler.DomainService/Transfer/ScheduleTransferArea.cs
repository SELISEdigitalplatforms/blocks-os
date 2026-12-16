using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Scheduler.DomainService.Transfer
{
    /// <summary>
    /// The schedule area: matched by schedule id (only in the project and organization it was exported from), with
    /// Update / Add as a copy / Skip per row, files in Cloud &gt; Default &gt; Schedule.
    /// </summary>
    public sealed class ScheduleTransferArea : TransferArea
    {
        public override string Area => TransferAreas.Scheduler;

        public override string Format => ScheduleTransferRules.Format;

        public override int FormatVersion => ScheduleTransferRules.CurrentVersion;

        public override TransferKeyKind KeyKind => TransferKeyKind.Id;

        public override TransferRowChoice RowChoice => TransferRowChoice.UpdateCopySkip;

        public override string? StorageFolder => "Schedule";
    }

    /// <summary>The schedule rows of an import, from <see cref="IScheduleTransferService.PreviewAsync"/>.</summary>
    public sealed class ScheduleImportPreviewer(IScheduleTransferService schedules) : ITransferImportPreviewer
    {
        public string Area => TransferAreas.Scheduler;

        public Task<ImportPreview> PreviewAsync(TransferImportInput input, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(input);
            return schedules.PreviewAsync(input.Envelope.Items, input.Envelope.MaskedValues, input.SamePlace, ct);
        }
    }

    public static class ScheduleTransferServiceCollectionExtensions
    {
        /// <summary>
        /// The schedule area and its preview, for the hosts that register S1 and S2 (the Api and the Worker's logic part);
        /// <see cref="IScheduleTransferService"/> comes from <c>AddSchedulerServices</c>.
        /// </summary>
        public static IServiceCollection AddScheduleTransfer(this IServiceCollection services)
        {
            services.AddTransferArea<ScheduleTransferArea>();
            services.AddTransferImportPreviewer<ScheduleImportPreviewer>();
            return services;
        }
    }
}
