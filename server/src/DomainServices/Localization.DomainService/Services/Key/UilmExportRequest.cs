using Blocks.Genesis;
using Localization.DomainService.Shared.Utilities;

namespace Localization.DomainService.Services
{
    public class UilmExportRequest 
    {
        public const int MaxCorrelationIdLength = 128;

        /// <summary>
        /// command. OutputType: the file format: 0 Json, 3 Xlsx, 4 Csv or 5 Xlf. Xml (1) and Text (2) are refused.
        /// </summary>
        public OutputType OutputType { get; set; }
        /// <summary>
        /// command. MessageCoRelationId: echoed in the completion notification so the caller can match it (at most 128 characters).
        /// </summary>
        public string MessageCoRelationId { get; set; }

        /// <summary>The modules to export; null or empty means all.</summary>
        public List<string> AppIds { get; set; } = null;
        /// <summary>The languages to export, matched to the project's codes ignoring case; null or empty means all.</summary>
        public List<string> Languages { get; set; }
        /// <summary>An XLF template file id; ignored for other formats.</summary>
        public string ReferenceFileId { get; set; }
        /// <summary>Accepted and ignored.</summary>
        public string CallerTenantId { get; set; }
        /// <summary>Only keys updated at or after this time (inclusive).</summary>
        public DateTime? StartDate { get; set; }
        /// <summary>Only keys updated at or before this time (inclusive).</summary>
        public DateTime? EndDate { get; set; }
    }
}
