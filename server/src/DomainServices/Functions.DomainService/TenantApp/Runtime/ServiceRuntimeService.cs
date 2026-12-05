using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Tenants;

namespace Functions.DomainService.TenantApp.Runtime
{
    /// <summary>
    /// What the blocks-functions service asks OS for its Redis door (tenant pods no longer call OS): a tenant's runtime
    /// snapshot, and storing a pod's monitor batch it forwards. Machine-to-machine, checked with the service tokens.
    /// </summary>
    public interface IServiceRuntimeService
    {
        Task<TenantSnapshot> SnapshotAsync(string? bearerToken, string? tenantId, CancellationToken cancellationToken = default);

        Task StoreMonitorAsync(string? bearerToken, string? tenantId, TenantMonitorBatch? batch, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IServiceRuntimeService"/>
    public sealed class ServiceRuntimeService(
        IServiceCallerAuthenticator auth,
        IFunctionAppTenantRepository tenants,
        IBootstrapComposer composer,
        IFunctionAppMonitorIntakeService monitor) : IServiceRuntimeService
    {
        public async Task<TenantSnapshot> SnapshotAsync(string? bearerToken, string? tenantId, CancellationToken cancellationToken = default)
        {
            auth.RequireCallback(bearerToken);
            FunctionAppTenantIds.Require(tenantId);
            var tenant = await tenants.GetAsync(tenantId!, cancellationToken)
                ?? throw FunctionAppException.NotFound("No function app for this project.");
            return await composer.ComposeSnapshotAsync(tenant, cancellationToken);
        }

        public async Task StoreMonitorAsync(string? bearerToken, string? tenantId, TenantMonitorBatch? batch, CancellationToken cancellationToken = default)
        {
            auth.RequireMonitor(bearerToken);
            FunctionAppTenantIds.Require(tenantId);
            if (batch is null) throw FunctionAppException.BadRequest("A monitor batch is required.");
            // The tenant comes from the service (it read it from the tenant's own request stream), never from the batch.
            await monitor.StoreTenantBatchAsync(tenantId!, batch, cancellationToken);
        }
    }
}
