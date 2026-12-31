using Blocks.Genesis;

namespace Identifier.DomainService.Projects
{
    public class CreateProjectRequest
    {
        public string Name { get; set; }
        public bool IsAcceptBlocksTerms { get; set; }
        public bool IsUseBlocksExclusively { get; set; }
        public bool IsProduction { get; set; }
        public string? TenantGroupId { get; set; }
        public List<Resource>? Resources { get; set; }
        public List<ApplicationContext> applicationContexts { get; set; }

        /// <summary>
        /// The billing plan a brand-new project starts on (a plan code such as <c>starter</c>), or blank for the catalog's
        /// default plan. Ignored when <see cref="TenantGroupId"/> is set: an existing project keeps its subscription.
        /// </summary>
        public string? BillingPlanCode { get; set; }
    }

    public class ApplicationContext
    {
        public string Environment { get; set; } // e.g., DEV, STG, PROD
        public string Domain { get; set; } // e.g.,dev.example.com
        public string CookieDomain { get; set; }
    }

    public class CreateProjectResponse : BaseResponse
    {
        public string? TenantGroupId { get; set; }
    }

    public class Resource
    {
        public string ResourceId { get; set; }
        public string Name { get; set; }
        public string Link { get; set; }
        public DateTime CreatedDate { get; set; }
        public DateTime LastUpdatedDate { get; set; }
        /// <summary>Removing a repository archives it: the row is kept so re-adding the same
        /// repository restores it instead of creating a second entry. Reads filter these out.</summary>
        public bool IsArchived { get; set; }
    }
}
