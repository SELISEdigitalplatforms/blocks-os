using System.Collections.Concurrent;
using Blocks.Genesis;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Scans
{
    /// <summary>Code scan results per commit (tenant database <c>FunctionAppScanResults</c>).</summary>
    public interface IFunctionAppScanResultRepository
    {
        /// <summary>Writes the whole result of the commit (insert or replace).</summary>
        Task SaveAsync(FunctionAppScanResultEntity result, CancellationToken cancellationToken = default);

        Task<FunctionAppScanResultEntity?> GetAsync(string tenantId, string commitId, CancellationToken cancellationToken = default);

        /// <summary>Commit id → status, for the commits that have a result.</summary>
        Task<IReadOnlyDictionary<string, string>> GetStatusesAsync(string tenantId, IReadOnlyCollection<string> commitIds, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppScanResultRepository"/>
    public sealed class FunctionAppScanResultRepository(IDbContextProvider db) : IFunctionAppScanResultRepository
    {
        private readonly ConcurrentDictionary<string, Lazy<Task>> _indexed = new(StringComparer.Ordinal);

        public async Task SaveAsync(FunctionAppScanResultEntity result, CancellationToken cancellationToken = default)
        {
            var collection = await CollectionAsync(result.TenantId, cancellationToken);
            result.Id = result.CommitId;
            await collection.ReplaceOneAsync(r => r.Id == result.Id, result, new ReplaceOptions { IsUpsert = true }, cancellationToken);
        }

        public async Task<FunctionAppScanResultEntity?> GetAsync(string tenantId, string commitId, CancellationToken cancellationToken = default)
        {
            var collection = await CollectionAsync(tenantId, cancellationToken);
            return await collection.Find(r => r.TenantId == tenantId && r.CommitId == commitId).FirstOrDefaultAsync(cancellationToken);
        }

        public async Task<IReadOnlyDictionary<string, string>> GetStatusesAsync(string tenantId, IReadOnlyCollection<string> commitIds, CancellationToken cancellationToken = default)
        {
            if (commitIds.Count == 0) return new Dictionary<string, string>(StringComparer.Ordinal);
            var collection = await CollectionAsync(tenantId, cancellationToken);
            var items = await collection.Find(r => r.TenantId == tenantId && commitIds.Contains(r.CommitId))
                .Project(r => new { r.CommitId, r.Status }).ToListAsync(cancellationToken);
            return items.ToDictionary(r => r.CommitId, r => r.Status, StringComparer.Ordinal);
        }

        private async Task<IMongoCollection<FunctionAppScanResultEntity>> CollectionAsync(string tenantId, CancellationToken cancellationToken)
        {
            var collection = db.GetCollection<FunctionAppScanResultEntity>(tenantId, FunctionAppConstants.ScanResultsCollection);
            var work = _indexed.GetOrAdd(tenantId, _ => new Lazy<Task>(() => CreateIndexesAsync(collection)));
            try
            {
                await work.Value.WaitAsync(cancellationToken);
            }
            catch (MongoException)
            {
                // Try again on the next call instead of never.
                _indexed.TryRemove(tenantId, out _);
                throw;
            }
            return collection;
        }

        private static async Task CreateIndexesAsync(IMongoCollection<FunctionAppScanResultEntity> collection)
        {
            var keys = Builders<FunctionAppScanResultEntity>.IndexKeys;
            await collection.Indexes.CreateOneAsync(new CreateIndexModel<FunctionAppScanResultEntity>(keys.Ascending(r => r.CommitId)));
            await collection.Indexes.CreateOneAsync(new CreateIndexModel<FunctionAppScanResultEntity>(
                keys.Ascending(r => r.CreatedAt), new CreateIndexOptions { ExpireAfter = ScanLimits.ResultRetention }));
        }
    }
}
