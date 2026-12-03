namespace Configuration.DomainService.Mail.RequestModel
{
    /// <summary>
    /// <c>POST Mail/SetOrganizationDefaults</c>: adds organizations to, or removes them from, the organizations that use
    /// a Default organization configuration as their organization default.
    /// </summary>
    public class SetOrganizationDefaultsRequest
    {
        public string? ConfigurationId { get; set; }

        /// <summary>Organizations that start using the configuration; missing is read as none.</summary>
        public List<string>? Add { get; set; }

        /// <summary>Organizations that stop using it; missing is read as none. Not validated, so stale ids can go.</summary>
        public List<string>? Remove { get; set; }
    }
}
