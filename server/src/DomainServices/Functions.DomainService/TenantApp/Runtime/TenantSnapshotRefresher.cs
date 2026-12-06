using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.Genesis;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Tenants;

namespace Functions.DomainService.TenantApp.Runtime
{
    /// <summary>
    /// Brings a tenant's stored snapshot up to date with the project it describes. The snapshot shows project data (disabled,
    /// environment, allowed origins and application domains, cookie key, the JWT key, the root key) that changes outside the
    /// function app settings, so a change there goes the same way as a function app change: the version is raised, the snapshot
    /// written, and the pods told.
    /// </summary>
    public interface ITenantSnapshotRefresher
    {
        /// <summary>
        /// Composes the snapshot (from <paramref name="project"/> when given) and compares it with the stored one without the
        /// version. Same content: nothing changes (a stored snapshot with an older version is only updated). Different
        /// content: the tenant version is raised, the snapshot written with it and the change signal sent; an equal version is
        /// never rewritten in place. No stored snapshot: it is written. False when nothing was written (no function app record,
        /// or already current).
        /// </summary>
        Task<bool> RefreshAsync(string tenantId, Tenant? project = null, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="ITenantSnapshotRefresher"/>
    public sealed class TenantSnapshotRefresher(
        IFunctionAppTenantRepository tenants, IBootstrapComposer composer, ITenantSnapshotPublisher publisher, IFunctionAppChangeSignals signals) : ITenantSnapshotRefresher
    {
        public async Task<bool> RefreshAsync(string tenantId, Tenant? project = null, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            var tenant = await tenants.GetAsync(tenantId, cancellationToken);
            if (tenant is null) return false;

            var fresh = await composer.ComposeSnapshotAsync(tenant, project, cancellationToken);
            var stored = await publisher.ReadAsync(tenantId, cancellationToken);
            if (stored is null) return await publisher.WriteAsync(fresh, cancellationToken);

            if (SameContent(stored, fresh))
                return stored.Tenant.Version < fresh.Tenant.Version && await publisher.WriteAsync(fresh, cancellationToken);

            var bumped = await tenants.BumpVersionAsync(tenantId, cancellationToken);
            var written = await publisher.WriteAsync(await composer.ComposeSnapshotAsync(bumped, project, cancellationToken), cancellationToken);
            await signals.ConfigChangedAsync(tenantId, cancellationToken);
            return written;
        }

        /// <summary>Equal apart from <c>tenant.version</c>.</summary>
        internal static bool SameContent(TenantSnapshot a, TenantSnapshot b) => JsonNode.DeepEquals(WithoutVersion(a), WithoutVersion(b));

        private static JsonNode? WithoutVersion(TenantSnapshot snapshot)
        {
            var node = JsonSerializer.SerializeToNode(snapshot)!;
            node["tenant"]!["version"] = 0;
            return node;
        }
    }
}
