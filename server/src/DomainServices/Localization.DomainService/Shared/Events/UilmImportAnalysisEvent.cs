namespace Localization.DomainService.Shared.Events
{
    /// <summary>
    /// Asks the worker to analyse the file of a review the preview created (spec #305 §6.4): parse, compare with the
    /// project, store the rows and set the review <c>ready</c> or <c>failed</c>.
    /// </summary>
    public class UilmImportAnalysisEvent
    {
        public required string ReviewId { get; set; }
        public required string FileId { get; set; }
        public string? ProjectKey { get; set; }
        /// <summary>The user who started the review; the only one notified.</summary>
        public string? CreatedBy { get; set; }
        public string? MessageCoRelationId { get; set; }
        /// <summary>An XLF review's settings (spec #416 §6.2); null for other formats. The review document holds the same.</summary>
        public string? XlfLanguage { get; set; }
        public string? XlfModuleId { get; set; }
        public string? XlfNewModuleName { get; set; }
    }
}
