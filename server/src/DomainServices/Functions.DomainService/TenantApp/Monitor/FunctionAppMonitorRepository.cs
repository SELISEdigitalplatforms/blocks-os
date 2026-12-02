using Blocks.Genesis;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Monitor
{
    /// <summary>Writes of the Function App monitor stores (tenant database; service batch marks in the root database).</summary>
    public interface IFunctionAppMonitorRepository
    {
        /// <summary>Marks a batch id as stored; false when it was stored before.</summary>
        Task<bool> ClaimBatchAsync(string? tenantId, string batchId, CancellationToken cancellationToken = default);

        /// <summary>Forgets a batch mark after a failed write, so the sender's retry is stored.</summary>
        Task ReleaseBatchAsync(string? tenantId, string batchId, CancellationToken cancellationToken = default);

        Task InsertRunsAsync(string tenantId, IReadOnlyList<FunctionAppRunEntity> runs, CancellationToken cancellationToken = default);
        Task InsertLogsAsync(string tenantId, IReadOnlyList<FunctionAppRunLogEntity> logs, CancellationToken cancellationToken = default);

        /// <summary>Adds rows to the stored minute rows of the same (minute, function, pod).</summary>
        Task AddMinuteStatsAsync(string tenantId, IReadOnlyList<FunctionMinuteStatEntity> rows, CancellationToken cancellationToken = default);

        Task UpsertPodEventsAsync(string tenantId, IReadOnlyList<FunctionPodEventEntity> events, CancellationToken cancellationToken = default);

        /// <summary>Creates or updates a build; a null report keeps the stored one.</summary>
        Task UpsertBuildAsync(string tenantId, FunctionAppBuildEntity build, CancellationToken cancellationToken = default);

        Task InsertAuditAsync(string tenantId, IReadOnlyList<FunctionAppAuditEventEntity> events, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppMonitorRepository"/>
    public sealed class FunctionAppMonitorRepository : IFunctionAppMonitorRepository
    {
        private const int DuplicateKey = 11000;
        private readonly IDbContextProvider _db;
        private readonly FunctionAppMonitorIndexes _indexes;

        public FunctionAppMonitorRepository(IDbContextProvider db)
        {
            _db = db;
            _indexes = new FunctionAppMonitorIndexes(db);
        }

        private IMongoCollection<T> Collection<T>(string tenantId, string name) => _db.GetCollection<T>(tenantId, name);

        private IMongoCollection<MonitorBatchMarkEntity> Marks(string? tenantId) => tenantId is null
            ? _db.GetCollection<MonitorBatchMarkEntity>(FunctionAppConstants.ServiceBatchesCollection)
            : Collection<MonitorBatchMarkEntity>(tenantId, FunctionAppConstants.MonitorBatchesCollection);

        public async Task<bool> ClaimBatchAsync(string? tenantId, string batchId, CancellationToken cancellationToken = default)
        {
            await _indexes.EnsureAsync(tenantId, cancellationToken);
            try
            {
                await Marks(tenantId).InsertOneAsync(
                    new MonitorBatchMarkEntity { Id = batchId, TenantId = tenantId ?? string.Empty, ReceivedAt = DateTime.UtcNow },
                    cancellationToken: cancellationToken);
                return true;
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Code == DuplicateKey)
            {
                return false;
            }
        }

        public Task ReleaseBatchAsync(string? tenantId, string batchId, CancellationToken cancellationToken = default)
            => Marks(tenantId).DeleteOneAsync(m => m.Id == batchId, cancellationToken);

        public Task InsertRunsAsync(string tenantId, IReadOnlyList<FunctionAppRunEntity> runs, CancellationToken cancellationToken = default)
            => InsertIgnoringRepeatsAsync(tenantId, Collection<FunctionAppRunEntity>(tenantId, FunctionAppConstants.RunsCollection), runs, cancellationToken);

        public Task InsertLogsAsync(string tenantId, IReadOnlyList<FunctionAppRunLogEntity> logs, CancellationToken cancellationToken = default)
            => InsertIgnoringRepeatsAsync(tenantId, Collection<FunctionAppRunLogEntity>(tenantId, FunctionAppConstants.RunLogsCollection), logs, cancellationToken);

        public Task InsertAuditAsync(string tenantId, IReadOnlyList<FunctionAppAuditEventEntity> events, CancellationToken cancellationToken = default)
            => InsertIgnoringRepeatsAsync(tenantId, Collection<FunctionAppAuditEventEntity>(tenantId, FunctionAppConstants.AuditEventsCollection), events, cancellationToken);

        public async Task AddMinuteStatsAsync(string tenantId, IReadOnlyList<FunctionMinuteStatEntity> rows, CancellationToken cancellationToken = default)
        {
            if (rows.Count == 0) return;
            var update = Builders<FunctionMinuteStatEntity>.Update;
            var models = rows.Select(row =>
            {
                var definition = update
                    .SetOnInsert(s => s.TenantId, row.TenantId)
                    .SetOnInsert(s => s.Minute, row.Minute)
                    .SetOnInsert(s => s.FunctionId, row.FunctionId)
                    .SetOnInsert(s => s.PodName, row.PodName)
                    .Set(s => s.ReceivedAt, row.ReceivedAt)
                    .Inc(s => s.Count, row.Count)
                    .Inc(s => s.Errors, row.Errors)
                    .Inc(s => s.ColdStarts, row.ColdStarts)
                    .Inc(s => s.DurationMsSum, row.DurationMsSum)
                    .Max(s => s.DurationMsMax, row.DurationMsMax)
                    .Inc(s => s.BytesIn, row.BytesIn)
                    .Inc(s => s.BytesOut, row.BytesOut)
                    .Inc(s => s.RunsDropped, row.RunsDropped)
                    .Inc(s => s.LogsDropped, row.LogsDropped);
                foreach (var (bucket, count) in row.Histogram)
                {
                    definition = definition.Inc($"{nameof(FunctionMinuteStatEntity.Histogram)}.{bucket}", count);
                }
                return (WriteModel<FunctionMinuteStatEntity>)new UpdateOneModel<FunctionMinuteStatEntity>(
                    Builders<FunctionMinuteStatEntity>.Filter.Eq(s => s.Id, row.Id) & Builders<FunctionMinuteStatEntity>.Filter.Eq(s => s.TenantId, row.TenantId), definition) { IsUpsert = true };
            }).ToList();
            await _indexes.EnsureAsync(tenantId, cancellationToken);
            await Collection<FunctionMinuteStatEntity>(tenantId, FunctionAppConstants.MinuteStatsCollection)
                .BulkWriteAsync(models, new BulkWriteOptions { IsOrdered = false }, cancellationToken);
        }

        public async Task UpsertPodEventsAsync(string tenantId, IReadOnlyList<FunctionPodEventEntity> events, CancellationToken cancellationToken = default)
        {
            if (events.Count == 0) return;
            var models = events.Select(e => (WriteModel<FunctionPodEventEntity>)new ReplaceOneModel<FunctionPodEventEntity>(
                Builders<FunctionPodEventEntity>.Filter.Eq(x => x.Id, e.Id), e) { IsUpsert = true }).ToList();
            await _indexes.EnsureAsync(tenantId, cancellationToken);
            await Collection<FunctionPodEventEntity>(tenantId, FunctionAppConstants.PodEventsCollection)
                .BulkWriteAsync(models, new BulkWriteOptions { IsOrdered = false }, cancellationToken);
        }

        public async Task UpsertBuildAsync(string tenantId, FunctionAppBuildEntity build, CancellationToken cancellationToken = default)
        {
            var update = Builders<FunctionAppBuildEntity>.Update
                .Set(b => b.TenantId, build.TenantId)
                .Set(b => b.DeployId, build.DeployId)
                .Set(b => b.CommitId, build.CommitId)
                .Set(b => b.Status, build.Status)
                .Set(b => b.Stage, build.Stage)
                .Set(b => b.Hash, build.Hash)
                .Set(b => b.ImageDigest, build.ImageDigest)
                .Set(b => b.DurationsMs, build.DurationsMs)
                .Set(b => b.ErrorCount, build.ErrorCount)
                .Set(b => b.WarningCount, build.WarningCount)
                .Set(b => b.Codes, build.Codes)
                .Set(b => b.StartedAt, build.StartedAt)
                .Set(b => b.FinishedAt, build.FinishedAt)
                .Set(b => b.ReceivedAt, build.ReceivedAt);
            if (build.ReportJson is not null) update = update.Set(b => b.ReportJson, build.ReportJson);
            if (build.Log is not null) update = update.Set(b => b.Log, build.Log);
            if (build.SbomJson is not null) update = update.Set(b => b.SbomJson, build.SbomJson);
            await _indexes.EnsureAsync(tenantId, cancellationToken);
            await Collection<FunctionAppBuildEntity>(tenantId, FunctionAppConstants.BuildsCollection)
                .UpdateOneAsync(b => b.Id == build.Id && b.TenantId == build.TenantId, update, new UpdateOptions { IsUpsert = true }, cancellationToken);
        }

        private async Task InsertIgnoringRepeatsAsync<T>(string tenantId, IMongoCollection<T> collection, IReadOnlyList<T> documents, CancellationToken cancellationToken)
        {
            if (documents.Count == 0) return;
            await _indexes.EnsureAsync(tenantId, cancellationToken);
            try
            {
                await collection.InsertManyAsync(documents, new InsertManyOptions { IsOrdered = false }, cancellationToken);
            }
            catch (MongoBulkWriteException<T> ex) when (ex.WriteErrors.All(e => e.Code == DuplicateKey) && ex.WriteConcernError is null)
            {
                // A retried batch whose first try got partly in: the repeats are the same documents.
            }
        }
    }
}
