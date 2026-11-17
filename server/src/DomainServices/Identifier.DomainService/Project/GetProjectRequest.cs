using Blocks.Genesis;
using Identifier.DomainService.Entities;


namespace Identifier.DomainService.Projects
{
    public class GetProjectResponse : BaseQueryResponse<GetProjectResponseData>
    {

    }
    public class GetProjectResponseData : Project
    {
        public string TenantSlug { get; set; }

        /// <summary>
        /// Verbatim from the tenant document. Gates third-party token trust in Genesis;
        /// lowered automatically when the last active provider disappears, raised only via
        /// UpdateThirdPartyJwtEnabled when at least one active provider exists.
        /// </summary>
        public bool IsThirdPartyJwtEnabled { get; set; }
    }
}
