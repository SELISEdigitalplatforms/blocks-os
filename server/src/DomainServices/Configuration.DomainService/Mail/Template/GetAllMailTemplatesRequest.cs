namespace Configuration.DomainService.Mail.Template
{
    public class GetAllMailTemplatesRequest
    {
        /// <summary>1-based (story #373): an omitted page is page 1; the Api refuses a page below 1.</summary>
        public int PageNumber { get; set; } = 1;
        public int PageSize { get; set; }
        public string? SearchKey { get; set; }
        public string? SortProperty { get; set; }
        public bool IsDescending { get; set; }
        public string? MailConfigurationId { get; set; }
        public string? Language { get; set; }

        /// <summary>Only this organization's templates; missing or blank means the Default organization.</summary>
        public string? OrganizationId { get; set; }
    }
}




