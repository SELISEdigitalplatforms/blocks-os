using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Runtime;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>What a deploy or rollback needs in place before OS asks the service: the tenant logins and the tenant snapshot.</summary>
    public interface IDeployPreparation
    {
        /// <summary>
        /// Issues the tenant logins (once) and writes the tenant snapshot to the Blocks Redis when it is newer than the stored
        /// one. The pods start from the snapshot, so a deploy must not go out before it is there. Throws when either fails.
        /// </summary>
        Task PrepareAsync(string tenantId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IDeployPreparation"/>
    public sealed class DeployPreparation(ITenantLoginService logins, ITenantSnapshotPublisher snapshots) : IDeployPreparation
    {
        public async Task PrepareAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            await logins.GetOrIssueAsync(tenantId, cancellationToken);
            await snapshots.PublishAsync(tenantId, cancellationToken);
        }
    }
}
