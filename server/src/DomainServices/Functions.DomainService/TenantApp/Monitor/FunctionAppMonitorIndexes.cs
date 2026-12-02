using System.Collections.Concurrent;
using Blocks.Genesis;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Monitor
{
    /// <summary>
    /// Creates the monitor indexes once per tenant and process (in code, the way the repository does it elsewhere):
    /// TTL indexes on ReceivedAt from the retention values, plus the read indexes of the UI.
    /// </summary>
    internal sealed class FunctionAppMonitorIndexes
    {
        private const string RootKey = "<root>";
        private readonly IDbContextProvider _db;
        private readonly ConcurrentDictionary<string, Lazy<Task>> _done = new(StringComparer.Ordinal);

        public FunctionAppMonitorIndexes(IDbContextProvider db)
        {
            _db = db;
        }

        public async Task EnsureAsync(string? tenantId, CancellationToken cancellationToken)
        {
            var key = tenantId ?? RootKey;
            var work = _done.GetOrAdd(key, _ => new Lazy<Task>(() => CreateAsync(tenantId, CancellationToken.None)));
            try
            {
                await work.Value.WaitAsync(cancellationToken);
            }
            catch (MongoException)
            {
                // Try again on the next write instead of never.
                _done.TryRemove(key, out _);
                throw;
            }
        }

        private async Task CreateAsync(string? tenantId, CancellationToken cancellationToken)
        {
            if (tenantId is null)
            {
                await Ttl<MonitorBatchMarkEntity>(_db.GetCollection<MonitorBatchMarkEntity>(FunctionAppConstants.ServiceBatchesCollection),
                    FunctionAppConstants.BatchIdRetention, cancellationToken);
                return;
            }

            await Ttl<MonitorBatchMarkEntity>(Tenant<MonitorBatchMarkEntity>(tenantId, FunctionAppConstants.MonitorBatchesCollection), FunctionAppConstants.BatchIdRetention, cancellationToken);

            var runs = Tenant<FunctionAppRunEntity>(tenantId, FunctionAppConstants.RunsCollection);
            await Ttl(runs, FunctionAppConstants.RunRetention, cancellationToken);
            await runs.Indexes.CreateOneAsync(new CreateIndexModel<FunctionAppRunEntity>(
                Builders<FunctionAppRunEntity>.IndexKeys.Ascending(r => r.TenantId).Ascending(r => r.FunctionId).Descending(r => r.EndedAt)), cancellationToken: cancellationToken);
            await runs.Indexes.CreateOneAsync(new CreateIndexModel<FunctionAppRunEntity>(
                Builders<FunctionAppRunEntity>.IndexKeys.Ascending(r => r.TenantId).Ascending(r => r.RequestId)), cancellationToken: cancellationToken);

            await CreateLogIndexesAsync(tenantId, cancellationToken);

            var minutes = Tenant<FunctionMinuteStatEntity>(tenantId, FunctionAppConstants.MinuteStatsCollection);
            await Ttl(minutes, FunctionAppConstants.MinuteStatsRetention, cancellationToken);
            await minutes.Indexes.CreateOneAsync(new CreateIndexModel<FunctionMinuteStatEntity>(
                Builders<FunctionMinuteStatEntity>.IndexKeys.Ascending(m => m.TenantId).Ascending(m => m.Minute)), cancellationToken: cancellationToken);

            var events = Tenant<FunctionPodEventEntity>(tenantId, FunctionAppConstants.PodEventsCollection);
            await Ttl(events, FunctionAppConstants.PodEventRetention, cancellationToken);
            await events.Indexes.CreateOneAsync(new CreateIndexModel<FunctionPodEventEntity>(
                Builders<FunctionPodEventEntity>.IndexKeys.Ascending(e => e.TenantId).Descending(e => e.At)), cancellationToken: cancellationToken);

            var builds = Tenant<FunctionAppBuildEntity>(tenantId, FunctionAppConstants.BuildsCollection);
            await Ttl(builds, FunctionAppConstants.BuildRetention, cancellationToken);
            await builds.Indexes.CreateOneAsync(new CreateIndexModel<FunctionAppBuildEntity>(
                Builders<FunctionAppBuildEntity>.IndexKeys.Ascending(b => b.TenantId).Ascending(b => b.DeployId)), cancellationToken: cancellationToken);

            var audit = Tenant<FunctionAppAuditEventEntity>(tenantId, FunctionAppConstants.AuditEventsCollection);
            await Ttl(audit, FunctionAppConstants.AuditRetention, cancellationToken);
            await audit.Indexes.CreateOneAsync(new CreateIndexModel<FunctionAppAuditEventEntity>(
                Builders<FunctionAppAuditEventEntity>.IndexKeys.Ascending(a => a.TenantId).Descending(a => a.At)), cancellationToken: cancellationToken);
        }

        private async Task CreateLogIndexesAsync(string tenantId, CancellationToken cancellationToken)
        {
            var logs = Tenant<FunctionAppRunLogEntity>(tenantId, FunctionAppConstants.RunLogsCollection);
            await Ttl(logs, FunctionAppConstants.RunLogRetention, cancellationToken);
            await logs.Indexes.CreateOneAsync(new CreateIndexModel<FunctionAppRunLogEntity>(
                Builders<FunctionAppRunLogEntity>.IndexKeys.Ascending(l => l.TenantId).Ascending(l => l.RequestId).Ascending(l => l.At)), cancellationToken: cancellationToken);
            // The log page (monitor/logs): by function and time, or by time only.
            await logs.Indexes.CreateOneAsync(new CreateIndexModel<FunctionAppRunLogEntity>(
                Builders<FunctionAppRunLogEntity>.IndexKeys.Ascending(l => l.TenantId).Ascending(l => l.FunctionId).Descending(l => l.At)), cancellationToken: cancellationToken);
            await logs.Indexes.CreateOneAsync(new CreateIndexModel<FunctionAppRunLogEntity>(
                Builders<FunctionAppRunLogEntity>.IndexKeys.Ascending(l => l.TenantId).Descending(l => l.At)), cancellationToken: cancellationToken);
        }

        private IMongoCollection<T> Tenant<T>(string tenantId, string name) => _db.GetCollection<T>(tenantId, name);

        private static Task Ttl<T>(IMongoCollection<T> collection, TimeSpan life, CancellationToken cancellationToken)
            => collection.Indexes.CreateOneAsync(
                new CreateIndexModel<T>(Builders<T>.IndexKeys.Ascending("ReceivedAt"), new CreateIndexOptions { ExpireAfter = life }),
                cancellationToken: cancellationToken);
    }
}
