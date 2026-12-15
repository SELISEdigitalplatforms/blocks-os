using MongoDB.Bson.Serialization.Attributes;

namespace Functions.DomainService.TenantApp.Audit
{
    /// <summary>
    /// One OS audit entry of the Function App (tenant database, <c>FunctionAppAuditEvents</c>): settings, config, plan,
    /// lockfile, live commit, permissions and playground sends. The Function BE keeps its own audit (deploys, pauses).
    /// TTL on <see cref="ReceivedAt"/> (OS clock).
    /// </summary>
    [BsonIgnoreExtraElements]
    public sealed class FunctionAppAuditEventEntity
    {
        [BsonId] public string Id { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public DateTime At { get; set; }
        public string? Actor { get; set; }
        public string? DeployId { get; set; }

        /// <summary>Who wrote it: <c>os</c>. Rows written before 2026-12-06 may say <c>service</c>.</summary>
        public string Source { get; set; } = string.Empty;
        public Dictionary<string, string> Details { get; set; } = [];
        public DateTime ReceivedAt { get; set; }
    }

    /// <summary>A page of items.</summary>
    public sealed record FunctionAppPage<T>(IReadOnlyList<T> Items, long TotalCount);
}
