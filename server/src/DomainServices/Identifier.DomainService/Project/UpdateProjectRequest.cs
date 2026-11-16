
namespace Identifier.DomainService.Projects
{
    public class UpdateProjectRequest
    {
        public ApplicationAction Action { get; set; }
        public Application Application { get; set; }
        public string? ApplicationDomain { get; set; }

        /// <summary>
        /// Opt in to tearing down the shared API host
        /// ("&lt;cname-label&gt;.&lt;cookie-domain&gt;") along with the application. Off by
        /// default, and for good reason: that host serves every application under
        /// the same cookie domain, in this project and in others, so removing it
        /// stops their API traffic until someone re-runs domain configuration.
        /// Only honoured when deleting a verified, customer-owned domain.
        /// </summary>
        public bool DeleteSharedApiHost { get; set; }
    }

    /// <summary>
    /// Operation to perform against a project's registered application entry.
    /// </summary>
    public enum ApplicationAction
    {
        /// <summary>Register a new application with the project.</summary>
        Add = 0,

        /// <summary>Update an existing application registration.</summary>
        Edit = 1,

        /// <summary>Remove an application registration from the project.</summary>
        Delete = 2,
    }

    public class Application
    {
        public string Domain { get; set; }
        public string CookieDomain { get; set; }
        public bool IsDomainVerified { get; set; }
    }
}
