using Microsoft.Extensions.Logging;
using Scheduler.DomainService.Utils;

namespace Functions.DomainService.TenantApp.Audit
{
    /// <summary>Writes an OS audit entry of the Function App.</summary>
    public interface IFunctionAppAuditWriter
    {
        /// <summary>Best effort: a failed write is logged, never thrown (the action itself already happened).</summary>
        Task WriteAsync(string tenantId, string type, string? actor, IReadOnlyDictionary<string, string>? details = null, CancellationToken cancellationToken = default);
    }

    /// <summary>Reads the OS audit entries for the console (page size 1 to 100).</summary>
    public interface IFunctionAppAuditQueryService
    {
        Task<FunctionAppPage<FunctionAppAuditEventEntity>> GetPageAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppAuditWriter"/>
    public sealed class FunctionAppAuditService(IFunctionAppAuditRepository repository, ILogger<FunctionAppAuditService> logger, TimeProvider? clock = null)
        : IFunctionAppAuditWriter, IFunctionAppAuditQueryService
    {
        private const int DefaultPageSize = 20;
        private const int MaxPageSize = 100;
        private readonly TimeProvider _clock = clock ?? TimeProvider.System;

        public async Task WriteAsync(string tenantId, string type, string? actor, IReadOnlyDictionary<string, string>? details = null, CancellationToken cancellationToken = default)
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            var entry = new FunctionAppAuditEventEntity
            {
                Id = Guid.NewGuid().ToString("N"), TenantId = tenantId, Type = type, At = now, Actor = actor, Source = "os",
                DeployId = details is not null && details.TryGetValue("deployId", out var deployId) ? deployId : null,
                Details = details is null ? [] : new Dictionary<string, string>(details, StringComparer.Ordinal), ReceivedAt = now,
            };
            try
            {
                await repository.InsertAsync(tenantId, entry, cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Function app audit {Type} of tenant {TenantId} was not stored", LogValue.Clean(type), LogValue.Clean(tenantId));
            }
        }

        public Task<FunctionAppPage<FunctionAppAuditEventEntity>> GetPageAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            return repository.PageAsync(tenantId, Math.Max(0, page), Math.Clamp(size <= 0 ? DefaultPageSize : size, 1, MaxPageSize), cancellationToken);
        }
    }
}
