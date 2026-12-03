namespace Localization.DomainService.Shared.Events
{
    public class UilmImportEvent
    {
        public string? MessageCoRelationId { get; set; }
        public required string FileId { get; set; }
        public string? ProjectKey { get; set; }
        /// <summary>The applied review, when the import was reviewed. Absent in messages sent before SPEC20.</summary>
        public string? ReviewId { get; set; }
        /// <summary>The reviewed file's sha256; the job fails with FILE_CHANGED when the stored bytes differ.</summary>
        public string? ContentHash { get; set; }
    }
}
