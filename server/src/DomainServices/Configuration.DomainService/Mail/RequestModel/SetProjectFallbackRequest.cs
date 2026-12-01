namespace Configuration.DomainService.Mail.RequestModel
{
    /// <summary><c>POST Mail/SetProjectFallback</c>: makes a configuration the project default, or stops it being one.</summary>
    public class SetProjectFallbackRequest
    {
        public string? ConfigurationId { get; set; }

        /// <summary>Nullable so a request without it is told so, rather than read as <c>false</c>.</summary>
        public bool? IsProjectFallback { get; set; }
    }
}
