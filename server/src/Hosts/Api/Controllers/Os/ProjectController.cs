using Blocks.Billing;
using Blocks.Genesis;
using Identifier.DomainService.Access;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Entities;
using Identifier.DomainService.Projects;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Blocks.Genesis.Entities.Os;


namespace Api.Controllers.Os
{
    [ApiController]
    [Route("[controller]/[action]")]

    public class ProjectController : ControllerBase
    {
        private readonly IProjectManagementService _projectManagementService;
        private readonly IValidator<CreateProjectRequest> _createProjectValidator;
        private readonly IValidator<UpdateProjectRequest> _updateProjectValidator;

        public ProjectController(IProjectManagementService projectManagementService,
                                 IValidator<CreateProjectRequest> createProjectValidator,
                                 IValidator<UpdateProjectRequest> updateProjectValidator)
        {
            _projectManagementService = projectManagementService;
            _createProjectValidator = createProjectValidator;
            _updateProjectValidator = updateProjectValidator;
        }

        [HttpPost]
        [ProtectedEndPoint("blocks-os::project::mutate-project")]
        // Optional: a blank TenantGroupId is a brand-new project, which belongs to nobody
        // yet. When a group IS supplied this appends an environment to it, and only the
        // owner may do that.
        [ProjectPolicy(OwnerOnly = true)]
        // Adding environments to an existing project asks billing first (one per environment; billing counts the
        // project's scopes). A brand-new project (no TenantGroupId) is checked against the default plan it starts on.
        [BillingGuard(BillingOperations.EnvironmentCreate, TenantGroupFrom = nameof(CreateProjectRequest.TenantGroupId), QuantityFrom = nameof(CreateProjectRequest.applicationContexts))]
        [RootConsoleApi]
        public async Task<CreateProjectResponse> Create([FromBody] CreateProjectRequest request)
        {
            var validationResult = await _createProjectValidator.ValidateAsync(request);

            if (!validationResult.IsValid)
            {
                return new CreateProjectResponse { Errors = validationResult.Errors.ToDictionary(e => string.IsNullOrWhiteSpace(e.PropertyName) ? "validation_error" : e.PropertyName, e => e.ErrorMessage), IsSuccess = false };
            }

            return await _projectManagementService.SaveProjectAsync(request);
        }


        [HttpGet]
        [ProtectedEndPoint("blocks-os::project::projects")]
        [RootConsoleApi]
        public async Task<List<GroupedProjectsDto>> Gets([FromQuery] GetProjectsRequest request)
        {
            return await _projectManagementService.GetAllAsync(request);
        }

        [HttpPost]
        [ProtectedEndPoint("blocks-os::project::restore-project")]
        [ProjectPolicy(OwnerOnly = true)]
        [RootConsoleApi]
        public async Task<RestoreProjectResponse> Restore([FromBody] RestoreProjectRequest restoreProjectRequest)
        {
            return await _projectManagementService.RestoreProjectAsync(restoreProjectRequest);
        }

        [HttpGet]
        [ProtectedEndPoint("blocks-os::project::projects")]
        [RootConsoleApi]
        public async Task<bool> GetProjectStatus([FromQuery] GetProjectStatusRequest request)
        {
            return await _projectManagementService.GetProjectStatusAsync(request.ItemId);
        }


        [HttpGet]
        [ProtectedEndPoint("blocks-os::project::projects")]
        public async Task<GetProjectResponse> Get()
        {
            return await _projectManagementService.GetAsync();
        }


        [HttpPost]
        [ProtectedEndPoint("blocks-os::project::mutate-project")]
        // Saving a new custom domain asks billing; other changes add none and are not checked (CustomDomainUsageCounter).
        [BillingGuard(BillingOperations.DomainConfigure)]
        public async Task<BaseResponse> UpdateProject([FromBody] UpdateProjectRequest request)
        {
            var validationResult = await _updateProjectValidator.ValidateAsync(request);

            if (!validationResult.IsValid)
            {
                return new BaseResponse { IsSuccess = false, Errors = validationResult.Errors.ToDictionary(e => e.PropertyName, e => e.ErrorMessage) };
            }

            return await _projectManagementService.UpdateProjectAsync(request);
        }


        [HttpPost]
        [ProtectedEndPoint("blocks-os::project::mutate-project")]
        [ProjectPolicy("settings::rename")]
        [RootConsoleApi]
        public async Task<BaseResponse> UpdateProjectGroup([FromBody] UpdateProjectGroupRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.ProjectGroupId))
            {
                return new BaseResponse { IsSuccess = false, Errors = new Dictionary<string, string> { { "property_missing", "ProjectGroupId or ProjectName should not be empty" } } };
            }

            return await _projectManagementService.UpdateTenantGroupAsync(new UpdateTenantGroupRequest { TenantGroupId = request.ProjectGroupId, Name = request.Name });
        }

        // Deprecated: use UpdateProjectGroup
        [Obsolete("Renamed to UpdateProjectGroup.")]
        [HttpPost]
        [ProtectedEndPoint("blocks-os::project::mutate-project")]
        [ProjectPolicy("settings::rename")]
        public async Task<BaseResponse> UpdateTenantGroup([FromBody] UpdateTenantGroupRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.TenantGroupId))
            {
                return new BaseResponse { IsSuccess = false, Errors = new Dictionary<string, string> { { "property_missing", "TenantGroupId or ProjectNane should not be empty" } } };
            }

            return await UpdateProjectGroup(new UpdateProjectGroupRequest { ProjectGroupId = request.TenantGroupId, Name = request.Name });
        }


        [HttpPost]
        [ProtectedEndPoint("blocks-os::project::delete-project")]
        [ProjectPolicy(OwnerOnly = true)]
        public async Task<BaseResponse> Disable([FromBody] DisableProjectRequest request)
        {
            return await _projectManagementService.DisableProjectAsync(BlocksContext.GetContext()?.TenantId ?? string.Empty);
        }

        [HttpGet]
        [ProtectedEndPoint("blocks-os::project::asset")]
        [ProjectPolicy("repositories::view")]
        [RootConsoleApi]
        public async Task<GetAssetResponse> GetAsset([FromQuery] GetAssetRequest request)
        {
            return await _projectManagementService.GetAssetAsync(request);   
        }

        [HttpPost]
        [ProtectedEndPoint("blocks-os::project::add-asset")]
        [ProjectPolicy("repositories::add")]
        [RootConsoleApi]
        public async Task<AddAssetResponse> AddAsset([FromBody] AddAssetRequest asset)
        {
            if (string.IsNullOrWhiteSpace(asset.TenantGroupId) || asset.Resource == null)
            {
                return new AddAssetResponse { IsSuccess = false, Errors = new Dictionary<string, string> { { "invalid_asset", "Asset or GroupId cannot be null or empty" } } };
            }

            return await _projectManagementService.AddAssetAsync(asset);
        }

        [HttpPost]
        [ProtectedEndPoint("blocks-os::project::delete-asset")]
        [ProjectPolicy("repositories::delete")]
        [RootConsoleApi]
        public async Task<BaseResponse> DeleteAsset([FromBody] DeleteAssetRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.TenantGroupId) || string.IsNullOrWhiteSpace(request.ResourceId))
            {
                return new BaseResponse { IsSuccess = false, Errors = new Dictionary<string, string> { { "invalid_asset", "ResourceId or GroupId cannot be null or empty" } } };
            }

            return await _projectManagementService.DeleteAssetAsync(request);
        }

        [HttpPost]
        [ProtectedEndPoint("blocks-os::project::mutate-token-validation-params")]
        public async Task<BaseResponse> UpdateTokenValidationParameters([FromBody] UpdateTokenValidationParametersRequest request)
        {
            return await _projectManagementService.UpdateTokenValidationParametersAsync(request);
        }

        [HttpGet]
        [ProtectedEndPoint("blocks-os::project::token-validation-params")]
        public async Task<IActionResult> GetTokenValidationParameters([FromQuery] GetTokenValidationParametersRequest request)
        {
            return await _projectManagementService.GetProjectTokenValidationParametersAsync(BlocksContext.GetContext()?.TenantId ?? string.Empty);
        }

        [HttpPost]
        [ProtectedEndPoint("blocks-os::project::mutate-3rd-party-claims")]
        public async Task<SaveThirdPartyJWTClaimsResponse> SaveThirdPartyJWTClaims([FromBody] SaveThirdPartyJWTClaimsRequest request)
        {
            return await _projectManagementService.SaveThirdPartyJWTClaimsAsync(request);
        }

        [HttpGet]
        [ProtectedEndPoint("blocks-os::project::3rd-party-claims")]
        public async Task<ThirdPartyJWTClaims?> GetThirdPartyJWTClaims()
        {
            return await _projectManagementService.GetThirdPartyJWTClaimsAsync();
        }

        /// <summary>
        /// External identity providers this tenant accepts tokens from. Never returns a signing
        /// secret in any form -- only whether one is stored.
        /// </summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-os::project::3rd-party-claims")]
        public async Task<List<ThirdPartyJwtProviderResult>> GetThirdPartyJwtProviders()
        {
            return await _projectManagementService.GetThirdPartyJwtProvidersAsync();
        }

        /// <summary>
        /// Creates or updates one provider. An omitted signing secret leaves the stored one
        /// untouched rather than clearing it.
        /// </summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-os::project::mutate-3rd-party-claims")]
        public async Task<SaveThirdPartyJwtProviderResponse> SaveThirdPartyJwtProvider([FromBody] SaveThirdPartyJwtProviderRequest request)
        {
            return await _projectManagementService.SaveThirdPartyJwtProviderAsync(request);
        }

        /// <summary>
        /// Removes a provider and, with it, the encrypted signing secret it carried.
        /// </summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-os::project::mutate-3rd-party-claims")]
        public async Task<BaseResponse> DeleteThirdPartyJwtProvider([FromBody] DeleteThirdPartyJwtProviderRequest request)
        {
            return await _projectManagementService.DeleteThirdPartyJwtProviderAsync(request);
        }

        /// <summary>
        /// Turns third-party token trust on or off for the tenant. Off means such tokens are not
        /// accepted at all.
        /// </summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-os::project::mutate-token-validation-params")]
        public async Task<BaseResponse> UpdateThirdPartyJwtEnabled([FromBody] UpdateThirdPartyJwtEnabledRequest request)
        {
            return await _projectManagementService.UpdateThirdPartyJwtEnabledAsync(request);
        }
    }
}
