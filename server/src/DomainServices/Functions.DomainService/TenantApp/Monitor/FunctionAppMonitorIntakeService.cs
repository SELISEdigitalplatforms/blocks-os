using Functions.DomainService.TenantApp.Events;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Monitor
{
    /// <summary>Stores the service's monitor messages (batch id dedupe, pod events upserted by event id, minute rows added; runs and run logs live in the Function service).</summary>
    public interface IFunctionAppMonitorIntakeService
    {
        /// <summary>The minute summaries of one pod (<c>FunctionTenantMinutes</c>); the tenant is the one the service door verified.</summary>
        Task StoreTenantMinutesAsync(FunctionTenantMinutes message, CancellationToken cancellationToken = default);

        /// <summary>A service message (pod events, audit, builds of many tenants). Records of tenants not on pods are dropped.</summary>
        Task StoreServiceBatchAsync(FunctionServiceMonitor batch, CancellationToken cancellationToken = default);
    }

    /// <summary>OS-side audit entries (bootstrap, login rotation, runtime switch, deploy requests).</summary>
    public interface IFunctionAppAuditWriter
    {
        /// <summary>Best effort: a failed write is logged, never thrown (the action itself already happened).</summary>
        Task WriteAsync(string tenantId, string type, string? actor, IReadOnlyDictionary<string, string>? details = null, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppMonitorIntakeService"/>
    public sealed class FunctionAppMonitorIntakeService : IFunctionAppMonitorIntakeService, IFunctionAppAuditWriter
    {
        private readonly IFunctionAppMonitorRepository _repository;
        private readonly IFunctionAppTenantRepository _tenants;
        private readonly ILogger<FunctionAppMonitorIntakeService> _logger;
        private readonly TimeProvider _clock;

        public FunctionAppMonitorIntakeService(
            IFunctionAppMonitorRepository repository, IFunctionAppTenantRepository tenants,
            ILogger<FunctionAppMonitorIntakeService> logger, TimeProvider? clock = null)
        {
            _repository = repository;
            _tenants = tenants;
            _logger = logger;
            _clock = clock ?? TimeProvider.System;
        }

        public async Task StoreTenantMinutesAsync(FunctionTenantMinutes message, CancellationToken cancellationToken = default)
        {
            MonitorBatchRules.CheckTenantMinutes(message);
            var tenantId = message.TenantId;
            if (await _tenants.GetAsync(tenantId, cancellationToken) is null)
            {
                _logger.LogWarning("Minutes message {BatchId} names unknown function app tenant {TenantId}; dropped", message.BatchId, tenantId);
                return;
            }
            if (!await _repository.ClaimBatchAsync(tenantId, message.BatchId, cancellationToken)) return;

            var now = _clock.GetUtcNow().UtcDateTime;
            try
            {
                await _repository.AddMinuteStatsAsync(tenantId, Keep(message.Minutes.Select(m => MonitorRecordMapper.Minute(tenantId, m, now))), cancellationToken);
            }
            catch
            {
                // The mark goes, so the redelivery is stored (minute rows written before the failure may then count twice).
                await _repository.ReleaseBatchAsync(tenantId, message.BatchId, CancellationToken.None);
                throw;
            }

            if (message is { DroppedItems: > 0 } or { ForgedEvents: > 0 })
            {
                _logger.LogWarning("Function app pod {Pod} of tenant {TenantId} reports {Dropped} dropped items and {Forged} forged events",
                    MonitorRecordMapper.Cut(message.PodName, MonitorLimits.MaxPodNameChars), tenantId, message.DroppedItems, message.ForgedEvents);
            }
        }

        public async Task StoreServiceBatchAsync(FunctionServiceMonitor batch, CancellationToken cancellationToken = default)
        {
            MonitorBatchRules.CheckServiceBatch(batch);
            if (batch.DroppedItems > 0) _logger.LogWarning("Function service dropped {Dropped} monitor items before message {BatchId}", batch.DroppedItems, batch.BatchId);
            if (!await _repository.ClaimBatchAsync(null, batch.BatchId, cancellationToken)) return;

            var now = _clock.GetUtcNow().UtcDateTime;
            try
            {
                foreach (var tenantId in await PodsTenantsAsync(batch, cancellationToken))
                {
                    await StoreServiceRecordsAsync(tenantId, batch, now, cancellationToken);
                }
            }
            catch
            {
                await _repository.ReleaseBatchAsync(null, batch.BatchId, CancellationToken.None);
                throw;
            }
        }

        public async Task WriteAsync(string tenantId, string type, string? actor, IReadOnlyDictionary<string, string>? details = null, CancellationToken cancellationToken = default)
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            try
            {
                await _repository.InsertAuditAsync(tenantId,
                [
                    new FunctionAppAuditEventEntity
                    {
                        Id = Guid.NewGuid().ToString("N"), TenantId = tenantId, Type = type, At = now, Actor = actor, Source = "os",
                        Details = details is null ? [] : new Dictionary<string, string>(details, StringComparer.Ordinal), ReceivedAt = now,
                    },
                ], cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Function app audit {Type} of tenant {TenantId} was not stored", type, tenantId);
            }
        }

        private async Task StoreServiceRecordsAsync(string tenantId, FunctionServiceMonitor batch, DateTime now, CancellationToken cancellationToken)
        {
            await _repository.UpsertPodEventsAsync(tenantId,
                Keep(batch.PodEvents.Where(e => e.TenantId == tenantId).Select(e => MonitorRecordMapper.PodEvent(e, now))), cancellationToken);
            await _repository.InsertAuditAsync(tenantId,
                Keep(batch.AuditEvents.Where(e => e.TenantId == tenantId).Select(e => MonitorRecordMapper.Audit(e, now))), cancellationToken);
            foreach (var build in batch.Builds.Where(b => b.TenantId == tenantId && !string.IsNullOrEmpty(b.BuildId)))
            {
                await _repository.UpsertBuildAsync(tenantId, MonitorRecordMapper.Build(build, now), cancellationToken);
            }
        }

        /// <summary>The tenants named in the batch that run on pods; records of others are dropped (logged).</summary>
        private async Task<List<string>> PodsTenantsAsync(FunctionServiceMonitor batch, CancellationToken cancellationToken)
        {
            var named = batch.PodEvents.Select(e => e.TenantId)
                .Concat(batch.AuditEvents.Select(e => e.TenantId))
                .Concat(batch.Builds.Select(b => b.TenantId))
                .Where(t => !string.IsNullOrEmpty(t))
                .Distinct(StringComparer.Ordinal);
            var result = new List<string>();
            foreach (var tenantId in named)
            {
                var tenant = await _tenants.GetAsync(tenantId, cancellationToken);
                if (tenant is not null) result.Add(tenantId);
                else _logger.LogWarning("Service monitor batch {BatchId} names unknown function app tenant {TenantId}; its records are dropped", batch.BatchId, tenantId);
            }
            return result;
        }

        private static List<T> Keep<T>(IEnumerable<T?> items) where T : class => [.. items.Where(i => i is not null).Select(i => i!)];
    }
}
