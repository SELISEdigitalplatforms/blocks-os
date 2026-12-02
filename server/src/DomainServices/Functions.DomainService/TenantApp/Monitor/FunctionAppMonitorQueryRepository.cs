using Blocks.Genesis;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Monitor
{
    /// <summary>Reads of the Function App monitor stores for the UI (one tenant, always filtered by TenantId).</summary>
    public interface IFunctionAppMonitorQueryRepository
    {
        Task<(IReadOnlyList<FunctionAppRunEntity> Items, long Total)> GetRunsAsync(string tenantId, string? functionId, int page, int size, CancellationToken cancellationToken = default);
        Task<IReadOnlyList<FunctionAppRunEntity>> GetRunsByRequestAsync(string tenantId, string requestId, CancellationToken cancellationToken = default);
        Task<IReadOnlyList<FunctionAppRunLogEntity>> GetLogsAsync(string tenantId, string requestId, int limit, CancellationToken cancellationToken = default);
        Task<IReadOnlyList<FunctionMinuteStatEntity>> GetMinuteStatsAsync(string tenantId, DateTime from, DateTime to, string? functionId, int limit, CancellationToken cancellationToken = default);
        Task<(IReadOnlyList<FunctionPodEventEntity> Items, long Total)> GetPodEventsAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default);
        Task<(IReadOnlyList<FunctionAppBuildEntity> Items, long Total)> GetBuildsAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default);
        Task<FunctionAppBuildEntity?> GetBuildAsync(string tenantId, string buildId, CancellationToken cancellationToken = default);
        Task<(IReadOnlyList<FunctionAppAuditEventEntity> Items, long Total)> GetAuditAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppMonitorQueryRepository"/>
    public sealed class FunctionAppMonitorQueryRepository : IFunctionAppMonitorQueryRepository
    {
        private readonly IDbContextProvider _db;

        public FunctionAppMonitorQueryRepository(IDbContextProvider db)
        {
            _db = db;
        }

        private IMongoCollection<T> Collection<T>(string tenantId, string name) => _db.GetCollection<T>(tenantId, name);

        public Task<(IReadOnlyList<FunctionAppRunEntity> Items, long Total)> GetRunsAsync(string tenantId, string? functionId, int page, int size, CancellationToken cancellationToken = default)
        {
            var filter = Builders<FunctionAppRunEntity>.Filter.Eq(r => r.TenantId, tenantId);
            if (!string.IsNullOrEmpty(functionId)) filter &= Builders<FunctionAppRunEntity>.Filter.Eq(r => r.FunctionId, functionId);
            return PageAsync(Collection<FunctionAppRunEntity>(tenantId, FunctionAppConstants.RunsCollection), filter,
                Builders<FunctionAppRunEntity>.Sort.Descending(r => r.EndedAt), page, size, cancellationToken);
        }

        public async Task<IReadOnlyList<FunctionAppRunEntity>> GetRunsByRequestAsync(string tenantId, string requestId, CancellationToken cancellationToken = default)
            => await Collection<FunctionAppRunEntity>(tenantId, FunctionAppConstants.RunsCollection)
                .Find(r => r.TenantId == tenantId && r.RequestId == requestId).Limit(20).ToListAsync(cancellationToken);

        public async Task<IReadOnlyList<FunctionAppRunLogEntity>> GetLogsAsync(string tenantId, string requestId, int limit, CancellationToken cancellationToken = default)
            => await Collection<FunctionAppRunLogEntity>(tenantId, FunctionAppConstants.RunLogsCollection)
                .Find(l => l.TenantId == tenantId && l.RequestId == requestId)
                .SortBy(l => l.At).ThenBy(l => l.Seq).Limit(limit).ToListAsync(cancellationToken);

        public async Task<IReadOnlyList<FunctionMinuteStatEntity>> GetMinuteStatsAsync(string tenantId, DateTime from, DateTime to, string? functionId, int limit, CancellationToken cancellationToken = default)
        {
            var f = Builders<FunctionMinuteStatEntity>.Filter;
            var filter = f.Eq(m => m.TenantId, tenantId) & f.Gte(m => m.Minute, from) & f.Lt(m => m.Minute, to);
            if (!string.IsNullOrEmpty(functionId)) filter &= f.Eq(m => m.FunctionId, functionId);
            return await Collection<FunctionMinuteStatEntity>(tenantId, FunctionAppConstants.MinuteStatsCollection)
                .Find(filter).SortBy(m => m.Minute).Limit(limit).ToListAsync(cancellationToken);
        }

        public Task<(IReadOnlyList<FunctionPodEventEntity> Items, long Total)> GetPodEventsAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default)
            => PageAsync(Collection<FunctionPodEventEntity>(tenantId, FunctionAppConstants.PodEventsCollection),
                Builders<FunctionPodEventEntity>.Filter.Eq(e => e.TenantId, tenantId),
                Builders<FunctionPodEventEntity>.Sort.Descending(e => e.At), page, size, cancellationToken);

        /// <summary>A page of builds without their log and SBOM (those are read with one build).</summary>
        public async Task<(IReadOnlyList<FunctionAppBuildEntity> Items, long Total)> GetBuildsAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default)
        {
            var collection = Collection<FunctionAppBuildEntity>(tenantId, FunctionAppConstants.BuildsCollection);
            var filter = Builders<FunctionAppBuildEntity>.Filter.Eq(b => b.TenantId, tenantId);
            var total = await collection.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
            var items = await collection.Find(filter)
                .Project<FunctionAppBuildEntity>(Builders<FunctionAppBuildEntity>.Projection.Exclude(b => b.Log).Exclude(b => b.SbomJson))
                .Sort(Builders<FunctionAppBuildEntity>.Sort.Descending(b => b.ReceivedAt)).Skip(page * size).Limit(size).ToListAsync(cancellationToken);
            return (items, total);
        }

        public async Task<FunctionAppBuildEntity?> GetBuildAsync(string tenantId, string buildId, CancellationToken cancellationToken = default)
            => await Collection<FunctionAppBuildEntity>(tenantId, FunctionAppConstants.BuildsCollection)
                .Find(b => b.TenantId == tenantId && b.Id == buildId).FirstOrDefaultAsync(cancellationToken);

        public Task<(IReadOnlyList<FunctionAppAuditEventEntity> Items, long Total)> GetAuditAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default)
            => PageAsync(Collection<FunctionAppAuditEventEntity>(tenantId, FunctionAppConstants.AuditEventsCollection),
                Builders<FunctionAppAuditEventEntity>.Filter.Eq(a => a.TenantId, tenantId),
                Builders<FunctionAppAuditEventEntity>.Sort.Descending(a => a.At), page, size, cancellationToken);

        private static async Task<(IReadOnlyList<T> Items, long Total)> PageAsync<T>(
            IMongoCollection<T> collection, FilterDefinition<T> filter, SortDefinition<T> sort, int page, int size, CancellationToken cancellationToken)
        {
            var total = await collection.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
            var items = await collection.Find(filter).Sort(sort).Skip(page * size).Limit(size).ToListAsync(cancellationToken);
            return (items, total);
        }
    }
}
