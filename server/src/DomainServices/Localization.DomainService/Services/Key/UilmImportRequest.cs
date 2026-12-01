namespace Localization.DomainService.Services
{
    /// <summary>
    /// The body of <c>POST /Key/UilmImport</c>. <see cref="MessageCoRelationId"/> and <see cref="FileId"/> are the
    /// direct import (CLI, browser extension). With <see cref="ReviewId"/>, the reviewed import: the review is
    /// re-checked with <see cref="ContentHash"/> and <see cref="ReviewFingerprint"/> before the job is queued.
    /// </summary>
    public class UilmImportRequest
    {
        public string? MessageCoRelationId { get; set; }
        /// <summary>Required: a blank or missing id is refused with FILE_ID_REQUIRED.</summary>
        public string FileId { get; set; } = string.Empty;
        public string? ReviewId { get; set; }
        public string? ContentHash { get; set; }
        public string? ReviewFingerprint { get; set; }
    }
}
