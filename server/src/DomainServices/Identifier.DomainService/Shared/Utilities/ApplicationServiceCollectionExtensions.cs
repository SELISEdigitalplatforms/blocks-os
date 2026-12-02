using Blocks.DataAccess;
using Blocks.DataAccess;
using Blocks.Extension.DependencyInjection;
using Blocks.Genesis;
using Identifier.DomainService.Access;
using Identifier.DomainService.Access.Services;
using Identifier.DomainService.Certificate;
using Identifier.DomainService.ManagedService;
using Identifier.DomainService.ManagedService.Services;
using Identifier.DomainService.ManagedService.Validator;
using Identifier.DomainService.Migration;
using Identifier.DomainService.Migration.Services;
using Identifier.DomainService.People;
using Identifier.DomainService.PlatformAdmin.Access;
using Identifier.DomainService.PlatformAdmin.Certificates;
using Identifier.DomainService.PlatformAdmin.Tenants;
using Identifier.DomainService.Preference;
using Identifier.DomainService.Preference.Services;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared.Services;
using Identifier.DomainService.Shared.Utilities;
using Identifier.DomainService.Subscription.Services;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Storage.DomainService.Services;
using Storage.DomainService.Storage;
using Storage.DomainService.Storage.Validators;

namespace Identifier.DomainService.Shared
{
    public static class ApplicationServiceCollectionExtensions
    {
        public static void AddApplicationServices(this IServiceCollection services)
        {
            services.AddBlocksDataAccessOnce();

            // Register validator
            services.AddTransient<IValidator<CreateProjectRequest>, CreateProjectRequestValidator>();
            services.AddTransient<IValidator<UpdateAuthConfigRequest>, UpdateAuthConfigRequestValidator>();
            services.AddTransient<IValidator<UpdateProjectRequest>, UpdateProjectRequestValidator>();
            services.AddTransient<IValidator<RegisterServiceRequest>, RegisterServiceRequestValidator>();
            services.AddTransient<IValidator<MigrationRequest>, MigrationRequestValidator>();

   // Register services
            services.AddSingleton<IProjectManagementService, ProjectManagementService>();
            services.AddSingleton<IDataGatewayRootProvisioner, DataGatewayRootProvisioner>();
            services.AddSingleton<IStorageConfigurationSeedCopier, StorageConfigurationSeedCopier>();
            services.AddSingleton<IMailConfigurationSeedCopier, MailConfigurationSeedCopier>();
            services.AddSingleton<IProjectRepository, ProjectRepository>();

            services.AddSingleton<IDomainManagementService, DomainManagementService>();
            services.AddSingleton<ICertificateManager, CertificateManager>();
            services.AddSingleton<ICertificateStorageFactory, CertificateStorageFactory>();
            services.AddSingleton<IEncodingService, EncodingService>();
            services.AddSingleton<IServiceManagement, ServiceManagement>();
            services.AddSingleton<IServiceManagementRepository, ServiceManagementRepository>();
            services.AddSingleton<ISubscriptionRepository, SubscriptionRepository>();
            services.AddSingleton<ISubscriptionService, SubscriptionService>();
            services.AddSingleton<IMigrationService, MigrationService>();
            services.AddSingleton<IMigrationRepository, MigrationRepository>();
            services.AddSingleton<IMigrationNotificationService, MigrationNotificationService>();
   // People
            services.AddSingleton<IPeopleService, PeopleService>();
            services.AddSingleton<IPeopleInvitationMessenger, PeopleInvitationMessenger>();
            services.AddSingleton<IPeopleRepository, PeopleRepository>();
            // Built-in notifications to project owner + caller

            // User preferences (the caller's own settings, in the root key-value store)
            services.AddTransient<IValidator<SaveBlocksUserPreferenceRequest>, SaveBlocksUserPreferenceRequestValidator>();
            services.AddSingleton<IBlocksUserPreferenceService, BlocksUserPreferenceService>();

            // Project access (owner / contributor grants)
            // Scoped, not singleton: it caches the per-request access resolution through
            // IHttpContextAccessor, and a singleton would hand one caller's answer to the next.
            services.AddHttpContextAccessor();
            services.AddScoped<IProjectAccessService, ProjectAccessService>();
            services.AddScoped<ProjectPolicyFilter>();

            // Platform admin (impersonated into the root tenant): the policy every platform admin controller carries,
            // and its tenant list. Scoped: the access check reads the request's BlocksContext.
            services.AddScoped<IPlatformAdminAccess, PlatformAdminAccess>();
            services.AddScoped<IAuthorizationHandler, PlatformAdminAuthorizationHandler>();
            services.AddAuthorization(options => options.AddPolicy(
                PlatformAdminPolicy.Name,
                policy => policy.RequireAuthenticatedUser().AddRequirements(new PlatformAdminRequirement())));
            services.AddScoped<IPlatformTenantService, PlatformTenantService>();
            services.AddScoped<ITenantCertificateRenewalService, TenantCertificateRenewalService>();

            // Drivers
            services.AddTransient<IValidator<UpdateFileRequest>, UpdateFileRequestValidator>();

            services.RegisterBlocksStorageServices();

            // Registered after RegisterBlocksStorageServices: it resolves IStorageDriverService.
            services.AddSingleton<ICertificateUploadService, CertificateUploadService>();
        }
    }
}
