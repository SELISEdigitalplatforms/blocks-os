namespace Localization.DomainService.Services
{
    /// <summary>
    /// How an export job ended, as the worker reports it: the notification fields, whether a notification is due
    /// (not for a redelivered, already finished export), and an unexpected exception to rethrow after notifying.
    /// </summary>
    public sealed class UilmExportOutcome
    {
        public required string FileId { get; init; }
        public string? FileName { get; init; }
        public string? MessageCoRelationId { get; init; }
        public string? CreatedBy { get; init; }
        public required string Status { get; init; }
        public string? ErrorCode { get; init; }
        public string? ErrorMessage { get; init; }
        public int? KeyCount { get; init; }

        /// <summary>False when the job did nothing because its export had already finished (a redelivery).</summary>
        public bool ShouldNotify { get; init; } = true;

        /// <summary>A failure that was not an expected export failure; the worker rethrows it after notifying.</summary>
        public Exception? Unexpected { get; init; }

        public bool IsSuccess => Status == UilmExportStatus.Ready;
    }
}
