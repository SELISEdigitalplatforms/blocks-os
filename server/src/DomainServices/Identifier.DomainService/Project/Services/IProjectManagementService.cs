using Blocks.Genesis;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Entities;
using Identifier.DomainService.Shared;
using Identifier.DomainService.Shared.Entities;
using Microsoft.AspNetCore.Mvc;
using System.Threading.Tasks;
using Blocks.Genesis.Entities.Os;

namespace Identifier.DomainService.Projects
{
    public interface IProjectManagementService
    {
        Task<CreateProjectResponse> SaveProjectAsync(CreateProjectRequest project);
        Task ConfigureProjectAsync(Tenant project, ProjectStatusTracer? projectStatus = null);

        /// <summary>Uploads a tenant's public token certificate the way provisioning does, and returns its download url.</summary>
        Task<string> UploadPublicCertificateAsync(System.Security.Cryptography.X509Certificates.X509Certificate2 publicKeyCertificate, Tenant project);
        Task<List<GroupedProjectsDto>> GetAllAsync(GetProjectsRequest request);
        Task<GetProjectResponse> GetAsync();
        Task RestoreUnfinishedProjectAsync();
        Task<RestoreProjectResponse> RestoreProjectAsync(RestoreProjectRequest restoreProjectRequest);
        Task<bool> GetProjectStatusAsync(string itemId);
        Task<BaseResponse> UpdateProjectAsync(UpdateProjectRequest request);
        Task<BaseResponse> DisableProjectAsync(string projectId);
        Task<GetAssetResponse> GetAssetAsync(GetAssetRequest request);
        Task<AddAssetResponse> AddAssetAsync(AddAssetRequest asset);
        Task<BaseResponse> DeleteAssetAsync(DeleteAssetRequest request);
        Task<BaseResponse> UpdateTokenValidationParametersAsync(UpdateTokenValidationParametersRequest request);
        Task<IActionResult> GetProjectTokenValidationParametersAsync(string projectId);
        Task<SaveThirdPartyJWTClaimsResponse> SaveThirdPartyJWTClaimsAsync(SaveThirdPartyJWTClaimsRequest request);
        Task<ThirdPartyJWTClaims?> GetThirdPartyJWTClaimsAsync();

        Task<List<ThirdPartyJwtProviderResult>> GetThirdPartyJwtProvidersAsync();
        Task<SaveThirdPartyJwtProviderResponse> SaveThirdPartyJwtProviderAsync(SaveThirdPartyJwtProviderRequest request);
        Task<BaseResponse> DeleteThirdPartyJwtProviderAsync(DeleteThirdPartyJwtProviderRequest request);
        Task<BaseResponse> UpdateThirdPartyJwtEnabledAsync(UpdateThirdPartyJwtEnabledRequest request);
        Task<BaseResponse> UpdateTenantGroupAsync(UpdateTenantGroupRequest request);
    }
}
