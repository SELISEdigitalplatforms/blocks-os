using Functions.DomainService.TenantApp.Access;
using Functions.DomainService.TenantApp.Actions;
using Functions.DomainService.TenantApp.Catalog;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Packages;
using Functions.DomainService.TenantApp.Playground;
using Functions.DomainService.TenantApp.RunGrants;
using Functions.DomainService.TenantApp.Runtime;
using Functions.DomainService.TenantApp.Scans;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Tenants;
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
            // No client timeout: calls set their own, and SSE relays stay open.
            services.AddHttpClient(FunctionsServiceClient.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan);

            // Tenants.
            services.AddSingleton<IFunctionAppTenantRepository, FunctionAppTenantRepository>();
            services.AddSingleton<IFunctionAppSettingsService, FunctionAppSettingsService>();
            services.AddSingleton<IFunctionAppConfigService, FunctionAppConfigService>();

            // Tenant-scoped logins.
            services.AddSingleton<ITenantRedisLoginIssuer, RedisAclLoginIssuer>();
            services.AddSingleton<ITenantMongoLoginIssuer, MongoTenantLoginIssuer>();
            services.TryAddSingleton<ITenantBusRuleIssuer, NoBusRuleIssuer>();
            services.AddSingleton<ITenantLoginSecretStore, TenantLoginSecretStore>();
            services.AddSingleton<ITenantRedis, TenantRedis>();
            services.AddSingleton<IFunctionAppChangeSignals, FunctionAppChangeSignals>();
            services.AddSingleton<TenantLoginParts>();
            services.AddSingleton<ITenantLoginService, TenantLoginService>();

            // The tenant snapshot the service door starts pods from (Blocks Redis, written by OS).
            services.AddSingleton<ITenantJwtReader, TenantJwtReader>();
            services.AddSingleton<IBootstrapComposer, BootstrapComposer>();
            services.AddSingleton<ITenantSnapshotPublisher, TenantSnapshotPublisher>();
            services.AddSingleton<ITenantSnapshotRefresher, TenantSnapshotRefresher>();

            // Run grants: a retry's fresh caller token (old delegated retries), held by function code, issued through the service door (Redis request and reply).
            services.AddSingleton<IRunGrantStore, RedisRunGrantStore>();
            services.AddSingleton<IRunGrantRedeemer, GenesisRunGrantRedeemer>();
            services.AddSingleton<RunGrantParts>();
            services.AddSingleton<IRunGrantService, RunGrantService>();
            services.AddSingleton<RunGrantBusHandler>();
            services.AddSingleton<IActionRunGrantService, ActionRunGrantService>();

            // Monitor intake and reads.
            services.AddSingleton<IFunctionAppMonitorRepository, FunctionAppMonitorRepository>();
            services.AddSingleton<IFunctionAppMonitorQueryRepository, FunctionAppMonitorQueryRepository>();
            services.AddSingleton<FunctionAppMonitorIntakeService>();
            services.AddSingleton<IFunctionAppMonitorIntakeService>(sp => sp.GetRequiredService<FunctionAppMonitorIntakeService>());
            services.AddSingleton<IFunctionAppAuditWriter>(sp => sp.GetRequiredService<FunctionAppMonitorIntakeService>());
            services.AddSingleton<IFunctionAppMonitorQueryService, FunctionAppMonitorQueryService>();

            // Workspace.
            services.AddSingleton<IWorkspaceBlobRepository, WorkspaceBlobRepository>();
            services.AddSingleton<IWorkspaceCommitRepository, WorkspaceCommitRepository>();
            services.AddSingleton<IWorkingCopyRepository, WorkingCopyRepository>();
            services.TryAddSingleton<IWorkspaceFileChecker, NoWorkspaceFileChecker>();
            services.AddSingleton<IWorkspaceService, WorkspaceService>();

            // Function permissions (access.resource) in the project's IAM and the "Who can call" panel.
            services.AddSingleton<IFunctionPermissionRepository, FunctionPermissionRepository>();
            services.AddSingleton<IFunctionResourceUsage, FunctionResourceUsage>();
            services.AddSingleton<IFunctionPermissionService, FunctionPermissionService>();
            services.AddSingleton<IFunctionAccessQueryRepository, FunctionAccessQueryRepository>();
            services.AddSingleton<IFunctionAccessQueryService, FunctionAccessQueryService>();
            services.AddSingleton<IWorkspaceCommitService, WorkspaceCommitService>();
            services.AddSingleton<IWorkspaceBatchService, WorkspaceBatchService>();
            services.AddSingleton<IWorkspaceSyncService, WorkspaceSyncService>();

            // npm search.
            services.AddSingleton<INpmRegistryClient, NpmRegistryClient>();
            services.AddSingleton<INpmPackageService, NpmPackageService>();

            // Deploy and control through the blocks-functions service.
            services.AddSingleton<IOsServiceTokenIssuer, OsServiceTokenIssuer>();
            services.AddSingleton<IFunctionsServiceClient, FunctionsServiceClient>();
            services.AddSingleton<IFunctionAppDeployRepository, FunctionAppDeployRepository>();
            services.AddSingleton<IDeployPreparation, DeployPreparation>();
            services.AddSingleton<IFunctionAppLockfileRepository, FunctionAppLockfileRepository>();
            services.AddSingleton<IFunctionAppLockfileService, FunctionAppLockfileService>();
            services.AddSingleton<IBuildRequestComposer, BuildRequestComposer>();
            services.AddSingleton<IFunctionAppDeployService, FunctionAppDeployService>();
            services.AddSingleton<IFunctionAppRunsService, FunctionAppRunsService>();
            services.AddSingleton<IDeployLockfileService, DeployLockfileService>();
            services.AddSingleton<IPendingLockfileRepository, PendingLockfileRepository>();
            services.AddSingleton<DeployFinishedParts>();
            services.AddSingleton<IDeployFinishedService, DeployFinishedService>();

            // Early security checks of the editor (warn only; the deploy scan is the gate).
            services.AddSingleton<IFunctionAppScanClient, FunctionAppScanClient>();
            services.AddSingleton<IFunctionAppPackageScanService, FunctionAppPackageScanService>();
            services.AddSingleton<IFunctionAppScanResultRepository, FunctionAppScanResultRepository>();
            services.AddSingleton<ICodeScanRunner, CodeScanRunner>();
            services.AddSingleton<CodeScanQueue>();
            services.AddSingleton<ICodeScanQueue>(sp => sp.GetRequiredService<CodeScanQueue>());
            services.AddSingleton<IFunctionAppCodeScanService, FunctionAppCodeScanService>();

            // Deployed functions (workflow editor) and the workflow "function" step's calls to the Gateway.
            services.AddSingleton<IDeployedFunctionCatalog, DeployedFunctionCatalog>();
            services.AddHttpClient(Nodes.FunctionGatewayCall.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan);

            // Actions to the tenant inbox (used by the Worker's Action trigger).
            services.AddSingleton<ITenantInboxWriter, TenantInboxWriter>();
            services.AddSingleton<IFunctionAppActionRouter, FunctionAppActionRouter>();

            // Playground: saved requests of the team, and runs of one function through the inbox.
            services.AddSingleton<ISavedRequestRepository, SavedRequestRepository>();
            services.AddSingleton<ISavedRequestService, SavedRequestService>();
            services.AddSingleton<IPlaygroundRunService, PlaygroundRunService>();
            return services;
        }

        /// <summary>Api only: the reader of the code scan queue (commits are made by the Api; the Worker never queues a scan).</summary>
        public static IServiceCollection AddFunctionAppApiServices(this IServiceCollection services)
        {
            services.AddHostedService(sp => sp.GetRequiredService<CodeScanQueue>());
            services.AddHostedService<OsJwksPublisher>();
            return services;
        }

        /// <summary>
        /// Worker only: what the service sends or asks over the bus and the Blocks Redis (no HTTP to OS) — the service events
        /// (<c>FunctionDeployFinished</c>, <c>FunctionServiceMonitor</c>, <c>FunctionTenantMinutes</c>), the run grant request
        /// consumer, the snapshot backfill and the JWKS the service checks OS tokens with.
        /// </summary>
        public static IServiceCollection AddFunctionAppWorkerServices(this IServiceCollection services)
        {
            services.AddHostedService<RunGrantBusConsumer>();
            services.AddHostedService<TenantSnapshotBackfillService>();
            services.AddHostedService<TenantUpdateSubscriber>();
            services.AddHostedService<PendingLockfileRetryService>();
            services.AddHostedService<OsJwksPublisher>();
            return services;
        }
    }
}
