using Identifier.DomainService.Access.History;

namespace Identifier.DomainService.Access.Services
{
    public interface IProjectAccessService
    {
        /// <summary>
        /// Resolves the caller's standing in one project group. Cached in <c>HttpContext.Items</c>
        /// for the life of the request, so the filter and the service behind it share one lookup
        /// instead of each paying for the tenant-id and membership queries.
        /// </summary>
        Task<ProjectAccessContext> ResolveAsync(string projectGroupId, CancellationToken cancellationToken = default);

        /// <summary>The group a single project belongs to, by tenant id or item id. Null if unknown.</summary>
        Task<string?> ResolveGroupOfProjectAsync(string projectRef);

        /// <summary>Everything an owner may grant, read from the key-value store.</summary>
        Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetCatalogAsync(CancellationToken cancellationToken = default);

        Task<GetMyAccessResponse> GetMyAccessAsync(string projectGroupId, CancellationToken cancellationToken = default);

        Task<SaveAccessPolicyResponse> SaveAccessPolicyAsync(SaveAccessPolicyRequest request, CancellationToken cancellationToken = default);

        /// <summary>
        /// The grants a member already holds in a group, used to seed the rows created when they
        /// are added to a further environment so the N rows stay identical.
        /// </summary>
        Task<List<string>> GetPoliciesForSeedingAsync(string projectGroupId, string userId);

        /// <summary>
        /// Everything that can be granted per environment, merged from every <c>project-feature-guards:</c> list
        /// document. Empty while the member access check is <c>Off</c>.
        /// </summary>
        Task<GetProjectFeaturesResponse> GetFeaturesAsync(string? projectGroupId, CancellationToken cancellationToken = default);

        /// <summary>Replaces a person's project page grants and environment grants, checking everything first.</summary>
        Task<SaveProjectAccessResponse> SaveProjectAccessAsync(SaveProjectAccessRequest request, CancellationToken cancellationToken = default);

        /// <summary>
        /// One page of a project's access history, newest first (SPEC38 §6.3). The owner check is the endpoint's filter.
        /// </summary>
        Task<GetProjectAccessHistoryResponse> GetHistoryAsync(GetProjectAccessHistoryRequest request, CancellationToken cancellationToken = default);

        /// <summary>Verifies every <c>[ProjectPolicy]</c> string in the assembly exists in the catalog.</summary>
        Task<IReadOnlyList<string>> FindUnknownPoliciesAsync(IEnumerable<string> declaredPolicies, CancellationToken cancellationToken = default);
    }
}
