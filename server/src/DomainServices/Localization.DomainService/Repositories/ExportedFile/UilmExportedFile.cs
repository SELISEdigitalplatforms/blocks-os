using Localization.DomainService.Services;
using MongoDB.Bson.Serialization.Attributes;

namespace Localization.DomainService.Repositories
{
    /// <summary>
    /// One export of a project's keys. Written <c>InProgress</c> when the export is queued and finished once, as
    /// <c>Ready</c> or <c>Failed</c>. Rows from before the status existed have only the first four fields and are Ready.
    /// </summary>
    [BsonIgnoreExtraElements]
    public class UilmExportedFile
    {
        [BsonId]
        public required string FileId { get; set; }
        public required string FileName { get; set; }
        /// <summary>UTC; the time the export was queued (the upload time for rows from before the status existed).</summary>
        public DateTime CreateDate { get; set; }
        public required string CreatedBy { get; set; }

        /// <summary><see cref="UilmExportStatus"/>; null on old rows, which read as Ready.</summary>
        [BsonIgnoreIfNull]
        public string? Status { get; set; }
        /// <summary>Json, Xlsx, Csv or Xlf.</summary>
        [BsonIgnoreIfNull]
        public string? OutputType { get; set; }
        /// <summary>The requested modules; empty means all.</summary>
        [BsonIgnoreIfNull]
        public List<string>? ModuleIds { get; set; }
        /// <summary>The requested languages in the project's spelling; empty means all.</summary>
        [BsonIgnoreIfNull]
        public List<string>? Languages { get; set; }
        /// <summary>Requested languages the project does not have.</summary>
        [BsonIgnoreIfNull]
        public List<string>? IgnoredLanguages { get; set; }
        [BsonIgnoreIfNull]
        public DateTime? StartDate { get; set; }
        [BsonIgnoreIfNull]
        public DateTime? EndDate { get; set; }
        /// <summary>Keys written; Ready only.</summary>
        [BsonIgnoreIfNull]
        public int? KeyCount { get; set; }
        /// <summary>Uploaded size in bytes; Ready only.</summary>
        [BsonIgnoreIfNull]
        public long? SizeBytes { get; set; }
        /// <summary>UTC; when the export became Ready or Failed.</summary>
        [BsonIgnoreIfNull]
        public DateTime? CompletedAt { get; set; }
        /// <summary><see cref="UilmExportErrorCodes"/>; Failed only.</summary>
        [BsonIgnoreIfNull]
        public string? ErrorCode { get; set; }
        /// <summary>English, at most 500 characters, no exception text; Failed only.</summary>
        [BsonIgnoreIfNull]
        public string? ErrorMessage { get; set; }
        [BsonIgnoreIfNull]
        public string? MessageCoRelationId { get; set; }

        /// <summary>
        /// Sets the status a reader sees: Ready for a row without one, and Failed with <c>EXPORT_TIMED_OUT</c> for an
        /// export still in progress <see cref="UilmExportStatus.Timeout"/> after it was queued. The stored row is not changed.
        /// </summary>
        public UilmExportedFile WithEffectiveStatus(DateTime utcNow)
        {
            if (string.IsNullOrEmpty(Status))
            {
                Status = UilmExportStatus.Ready;
            }
            else if (IsTimedOut(utcNow))
            {
                Status = UilmExportStatus.Failed;
                ErrorCode = UilmExportErrorCodes.ExportTimedOut;
                ErrorMessage = UilmExportErrorCodes.MessageFor(UilmExportErrorCodes.ExportTimedOut);
            }
            return this;
        }

        /// <summary>True for an export still in progress <see cref="UilmExportStatus.Timeout"/> after it was queued.</summary>
        public bool IsTimedOut(DateTime utcNow) =>
            Status == UilmExportStatus.InProgress && CreateDate < utcNow - UilmExportStatus.Timeout;
    }
}
