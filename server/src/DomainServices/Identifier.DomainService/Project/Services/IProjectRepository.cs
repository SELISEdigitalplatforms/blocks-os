using Blocks.Genesis;
using Identifier.DomainService.Entities;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Shared.Entities;
using MongoDB.Driver;
using Identifier.DomainService.Shared;
using Blocks.Genesis.Entities.Os;

namespace Identifier.DomainService.Projects
{
    public interface IProjectRepository
    {
        Task<Tenant> GetByDomainAsync(string name);

        /// <summary>
        /// True when a live project other than <paramref name="tenantId"/> has verified the custom domain
        /// <paramref name="normalizedDomain"/> (host only, lower case), stored in any of its forms. A domain
        /// that is only added there does not count, and platform hosts are never checked.
        /// </summary>
        Task<bool> IsCustomDomainVerifiedByAnotherProjectAsync(string normalizedDomain, string tenantId);

        /// <summary>The live environments in a project group; deleted (disabled) ones are left out.</summary>
        Task<List<Tenant>> GetByGroupIdAsync(string tenantGroupId);

        Task<Tenant> GetByIdAsync(string itemId);
        Task InsertProjectAsync(Tenant project);
        Task UpdateProjectAsync(Tenant project);
        Task SetPublicCertificatePathAsync(string itemId, string publicCertificatePath);

        /// <summary>Saves a renewed token certificate on the tenant: its public certificate path and issue date only.</summary>
        Task SetRenewedCertificateAsync(string itemId, string publicCertificatePath, DateTime issueDate);

        /// <summary>
        /// Replaces the private certificate stored under <paramref name="key"/> in TenantCertificates (every row with that
        /// key, since IAM reads the first one it finds), or adds it when there is none.
        /// </summary>
        Task ReplaceTenantCertificateAsync(string key, string value, string? userId);
        Task<List<GroupedProjectsDto>> GetAllByLastModifiedDateAsync(GetProjectsRequest request);
        Task SaveStatusTracerAsync(ProjectStatusTracer statusTrace);
        Task<List<ProjectStatusTracer>> GetAllUnfinishedProjectAsync();
        Task CreateDefaultConfigurationAsync(ProjectStatusTracer statusTrace, Tenant project);
        Task<long> GetOwnedProjectGroupCountAsync();
        Task<string?> GetOwnerUserIdAsync(string tenantId);

        /// <summary>
        /// The owner's membership row anywhere in a project group, or null for a group that has
        /// none yet. Used when provisioning a further environment so the new row is attributed to
        /// the group's owner rather than to whoever triggered the provisioning.
        /// </summary>
        Task<ProjectPeople?> GetGroupOwnerAsync(string tenantGroupId);

        /// <summary>
        /// A user's e-mail address from their IAM user record (root <c>Users</c>, by user id: the source of truth), else their
        /// user name when that is the address; null when the user is unknown or has neither.
        /// </summary>
        Task<string?> GetUserEmailAsync(string? userId);

        Task InsertPeopleAsync(ProjectPeople projectPeople);
        Task<bool> SaveTenantCertificateAsync(TenantCertificate tenantCertificate);
        Task<Tenant> GetByTenantIdAsync(string tenantId);
        Task<List<SsoInfo>> GetSsoInfoAsync();
        Task UpdateTenantAssetAsync(TenantAsset asset);
        Task<(TenantAsset assets, long totalCount)> GetTenantAssetAsync(GetAssetRequest request);
        Task<TenantAsset?> GetTenantAssetByGroupIdAsync(string tenantGroupId);
        Task SaveTenantAssetAsync(TenantAsset asset);
        /// <summary>Gives every live environment of the group a row for the repository, inserting where one is missing and refreshing the rest. Safe to repeat. Returns the rows inserted or changed.</summary>
        Task<long> SyncRepoResourceAsync(AddAssetRequest request);
        Task ArchiveRepoResourceAsync(DeleteAssetRequest request);
        Task SaveRepoInfoAsync(Tenant project, List<Resource>? resources);
        Task<BlocksGuid> GetBlocksGuidAsync(string tenantGroupId);
        Task<BaseResponse> SaveJWTClaimsAsync(ThirdPartyJWTClaims mapper);
        Task<ThirdPartyJWTClaims> GetThirdPartyJWTClaimsAsync(string itemId);
        /// <summary>The claims as the caller may see them: properties a column rule hides are left out. Never save them back.</summary>
        Task<ThirdPartyJWTClaims> GetThirdPartyJWTClaimsForViewAsync();

        Task<List<ThirdPartyJwtProvider>> GetThirdPartyJwtProvidersAsync(string tenantId);
        Task<ThirdPartyJwtProvider?> GetThirdPartyJwtProviderAsync(string tenantId, string itemId);
        Task SaveThirdPartyJwtProviderAsync(ThirdPartyJwtProvider provider);
        Task<bool> DeleteThirdPartyJwtProviderAsync(string tenantId, string itemId);
        Task<bool> IsExistingEnviroment(List<string> enviroments, string tenantGroupId);
        Task<List<Project>> GetSharedProjectsAsync(string? tenantGroupId);
        Task<List<Project>> GetProjectPeoplesAsync(string tenantGroupId);
        Task<List<string>> GetProjectIdsByGroupId(string projectGroupId);
        Task UpdateTenantGroupAsync(UpdateTenantGroupRequest request);
        Task DeletePrjectPeopleAsync(string tenantId);
        Task<ProjectStatusTracer?> GetUnfinishedProjectByIdAsync(string itemId);
    }
}
