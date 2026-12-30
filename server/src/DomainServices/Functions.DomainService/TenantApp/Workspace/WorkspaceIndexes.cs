using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>Index definitions of the workspace collections (stable names; creating an existing index is a no-op).</summary>
    internal static class WorkspaceIndexes
    {
        public const string CommitsByTenantNewest = "ix_tenant_createdat_desc";
        public const string WorkingCopiesByTenant = "ix_tenant";

        /// <summary>History list, commits touching a path and the version count: filter TenantId, sort/range CreatedAt.</summary>
        public static IReadOnlyList<CreateIndexModel<WorkspaceCommitEntity>> Commits { get; } =
        [
            new(Builders<WorkspaceCommitEntity>.IndexKeys.Ascending(c => c.TenantId).Descending(c => c.CreatedAt),
                new CreateIndexOptions { Name = CommitsByTenantNewest }),
        ];

        /// <summary>Listing every working copy of a tenant (filter TenantId).</summary>
        public static IReadOnlyList<CreateIndexModel<WorkingCopyEntity>> WorkingCopies { get; } =
        [
            new(Builders<WorkingCopyEntity>.IndexKeys.Ascending(w => w.TenantId),
                new CreateIndexOptions { Name = WorkingCopiesByTenant }),
        ];
    }

    /// <summary>Runs an index setup once per tenant and process. A failure is logged and tried again on the next call; it never fails the request.</summary>
    internal sealed class TenantIndexGate(ILogger? logger)
    {
        private readonly ConcurrentDictionary<string, Lazy<Task>> _done = new(StringComparer.Ordinal);

        public async Task EnsureAsync(string tenantId, Func<Task> create, CancellationToken cancellationToken)
        {
            var work = _done.GetOrAdd(tenantId, _ => new Lazy<Task>(create));
            try
            {
                await work.Value.WaitAsync(cancellationToken);
            }
            catch (MongoException ex)
            {
                _done.TryRemove(tenantId, out _);
                logger?.LogWarning(ex, "Workspace index setup failed for tenant {TenantId}; will retry on the next call", tenantId);
            }
        }
    }
}
