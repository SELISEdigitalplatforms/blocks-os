using System.Collections.Concurrent;
using Blocks.Genesis;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Audit
{
    /// <summary>Data access of <see cref="FunctionAppAuditEventEntity"/> (tenant database, always filtered by TenantId).</summary>
    public interface IFunctionAppAuditRepository
    {
        Task InsertAsync(string tenantId, FunctionAppAuditEventEntity entry, CancellationToken cancellationToken = default);

        /// <summary>Newest first.</summary>
        Task<FunctionAppPage<FunctionAppAuditEventEntity>> PageAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppAuditRepository"/>
    public sealed class FunctionAppAuditRepository(IDbContextProvider db) : IFunctionAppAuditRepository
    {
        private readonly ConcurrentDictionary<string, Lazy<Task>> _indexed = new(StringComparer.Ordinal);

        private IMongoCollection<FunctionAppAuditEventEntity> Collection(string tenantId)
            => db.GetCollection<FunctionAppAuditEventEntity>(tenantId, FunctionAppConstants.AuditEventsCollection);

        public async Task InsertAsync(string tenantId, FunctionAppAuditEventEntity entry, CancellationToken cancellationToken = default)
        {
            await EnsureIndexesAsync(tenantId, cancellationToken);
            await Collection(tenantId).InsertOneAsync(entry, cancellationToken: cancellationToken);
        }

        public async Task<FunctionAppPage<FunctionAppAuditEventEntity>> PageAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default)
        {
            var filter = Builders<FunctionAppAuditEventEntity>.Filter.Eq(a => a.TenantId, tenantId);
            var total = await Collection(tenantId).CountDocumentsAsync(filter, cancellationToken: cancellationToken);
            var items = await Collection(tenantId).Find(filter).SortByDescending(a => a.At).Skip(page * size).Limit(size).ToListAsync(cancellationToken);
            return new FunctionAppPage<FunctionAppAuditEventEntity>(items, total);
        }

        /// <summary>The TTL index on ReceivedAt and the read index, once per tenant and process; a failure is tried again on the next write.</summary>
        private async Task EnsureIndexesAsync(string tenantId, CancellationToken cancellationToken)
        {
            var work = _indexed.GetOrAdd(tenantId, id => new Lazy<Task>(() => CreateIndexesAsync(id)));
            try
            {
                await work.Value.WaitAsync(cancellationToken);
            }
            catch (MongoException)
            {
                _indexed.TryRemove(tenantId, out _);
                throw;
            }
        }

        private async Task CreateIndexesAsync(string tenantId)
        {
            var keys = Builders<FunctionAppAuditEventEntity>.IndexKeys;
            await Collection(tenantId).Indexes.CreateManyAsync(
            [
                new CreateIndexModel<FunctionAppAuditEventEntity>(keys.Ascending(a => a.ReceivedAt), new CreateIndexOptions { ExpireAfter = FunctionAppConstants.AuditRetention }),
                new CreateIndexModel<FunctionAppAuditEventEntity>(keys.Ascending(a => a.TenantId).Descending(a => a.At)),
            ]);
        }
    }
}
