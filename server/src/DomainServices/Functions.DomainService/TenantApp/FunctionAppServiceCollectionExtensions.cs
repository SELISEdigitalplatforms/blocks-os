using Functions.DomainService.TenantApp.Access;
using Functions.DomainService.TenantApp.Catalog;
using Functions.DomainService.TenantApp.Audit;
using Functions.DomainService.TenantApp.Packages;
using Functions.DomainService.TenantApp.Playground;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Transfer;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Functions.DomainService.TenantApp
{
    /// <summary>Registers the Tenant Function App (Api and Worker), the only function runtime.</summary>
    public static class FunctionAppServiceCollectionExtensions
    {
        public static IServiceCollection AddFunctionAppServices(this IServiceCollection services, IConfiguration? configuration)
        {
            var options = services.AddOptions<FunctionAppOptions>();
            if (configuration is not null) options.Bind(configuration.GetSection(FunctionAppOptions.SectionName));

            services.AddHttpClient(NpmRegistryClient.HttpClientName);

            // Tenants.
            services.AddSingleton<IFunctionAppTenantRepository, FunctionAppTenantRepository>();
            services.AddSingleton<IFunctionAppSettingsService, FunctionAppSettingsService>();
            services.AddSingleton<IFunctionAppConfigService, FunctionAppConfigService>();

            // OS audit (writes and the console's read).
            services.AddSingleton<IFunctionAppAuditRepository, FunctionAppAuditRepository>();
            services.AddSingleton<FunctionAppAuditService>();
            services.AddSingleton<IFunctionAppAuditWriter>(sp => sp.GetRequiredService<FunctionAppAuditService>());
            services.AddSingleton<IFunctionAppAuditQueryService>(sp => sp.GetRequiredService<FunctionAppAuditService>());

            // Workspace.
            services.AddSingleton<IWorkspaceBlobRepository, WorkspaceBlobRepository>();
            services.AddSingleton<IWorkspaceCommitRepository, WorkspaceCommitRepository>();
            services.AddSingleton<IWorkingCopyRepository, WorkingCopyRepository>();
            services.TryAddSingleton<IWorkspaceFileChecker, NoWorkspaceFileChecker>();
            services.AddSingleton<IWorkspaceService, WorkspaceService>();

            // The "Who can call" panel: reads the IAM permission of a function's access.resource (OS console creates it through IAM).
            services.AddSingleton<IFunctionPermissionRepository, FunctionPermissionRepository>();
            services.AddSingleton<IFunctionResourceUsage, FunctionResourceUsage>();
            services.AddSingleton<IFunctionAccessQueryRepository, FunctionAccessQueryRepository>();
            services.AddSingleton<IFunctionAccessQueryService, FunctionAccessQueryService>();
            services.AddSingleton<IWorkspaceCommitService, WorkspaceCommitService>();
            services.AddSingleton<IWorkspaceBatchService, WorkspaceBatchService>();
            services.AddSingleton<IWorkspaceSyncService, WorkspaceSyncService>();

            // Export and import of the whole project (zip or another project the caller can open).
            services.AddSingleton<IWorkspaceImportWriter, WorkspaceImportWriter>();
            services.AddSingleton<ITransferReader, TransferReader>();
            services.AddSingleton<IProjectDirectoryRepository, ProjectDirectoryRepository>();
            services.AddSingleton<IImportPreviewRepository, ImportPreviewRepository>();
            services.AddSingleton<IFunctionExportService, FunctionExportService>();
            services.AddSingleton<IFunctionImportService, FunctionImportService>();
            services.AddSingleton<IFunctionImportApplyService, FunctionImportApplyService>();

            // npm search.
            services.AddSingleton<INpmRegistryClient, NpmRegistryClient>();
            services.AddSingleton<INpmPackageService, NpmPackageService>();

            // What OS owns around a deploy (the console calls the blocks-functions service itself; OS never does): the plan,
            // the lockfile and the result the console records when its deploy succeeded.
            services.AddSingleton<IFunctionAppPlanService, FunctionAppPlanService>();
            services.AddSingleton<IFunctionAppLockfileRepository, FunctionAppLockfileRepository>();
            services.AddSingleton<IFunctionAppLockfileService, FunctionAppLockfileService>();
            services.AddSingleton<IDeployResultService, DeployResultService>();

            // Deployed functions (workflow editor) and the workflow "function" step's calls to the Gateway.
            services.AddSingleton<IDeployedFunctionCatalog, DeployedFunctionCatalog>();
            services.AddHttpClient(Nodes.FunctionGatewayCall.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan);

            // Playground: saved requests of the team. Runs of one function (send an Action, run a schedule now) are the
            // blocks-functions service's (the console calls it); OS writes nothing to the functions Redis.
            services.AddSingleton<ISavedRequestRepository, SavedRequestRepository>();
            services.AddSingleton<ISavedRequestService, SavedRequestService>();
            return services;
        }
    }
}
