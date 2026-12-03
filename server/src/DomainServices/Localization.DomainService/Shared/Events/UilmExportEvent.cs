using Localization.DomainService.Shared.Utilities;

namespace Localization.DomainService.Shared.Events
{
    public class UilmExportEvent
    {
        public string? MessageCoRelationId { get; set; }
        public required string FileId { get; set; }
        public string? ProjectKey { get; set; }
        public OutputType OutputType { get; set; }
        public List<string> AppIds { get; set; } = null;
        /// <summary>The project's spelling of the requested languages; empty means all.</summary>
        public List<string> Languages { get; set; }
        public string ReferenceFileId { get; set; }
        public string CallerTenantId { get; set; }
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        /// <summary>The file name chosen at queue time; null on events queued before it was sent.</summary>
        public string? FileName { get; set; }
        /// <summary>UTC queue time; null on events queued before it was sent.</summary>
        public DateTime? RequestedAt { get; set; }
    }
}
