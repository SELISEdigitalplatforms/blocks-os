using MongoDB.Bson.Serialization.Attributes;

namespace Functions.DomainService.TenantApp.Monitor
{
    // Stored monitor data of the Function App (tenant database). Every document carries TenantId (filters use it too)
    // and ReceivedAt (OS clock): the TTL indexes use ReceivedAt, so a sender clock that is far off cannot make data
    // expire at once or never.

    [BsonIgnoreExtraElements]
    public sealed class FunctionAppRunEntity
    {
        [BsonId] public string Id { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string RequestId { get; set; } = string.Empty;
        public string FunctionId { get; set; } = string.Empty;
        public string Trigger { get; set; } = string.Empty;
        public string Outcome { get; set; } = string.Empty;
        public int? HttpStatus { get; set; }
        public string? ErrorCode { get; set; }
        public long DurationMs { get; set; }
        public bool ColdStart { get; set; }
        public long BytesIn { get; set; }
        public long BytesOut { get; set; }
        public DateTime EndedAt { get; set; }
        public string PodName { get; set; } = string.Empty;
        public DateTime ReceivedAt { get; set; }
    }

    [BsonIgnoreExtraElements]
    public sealed class FunctionAppRunLogEntity
    {
        [BsonId] public string Id { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string RequestId { get; set; } = string.Empty;
        public string FunctionId { get; set; } = string.Empty;
        public string Level { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        /// <summary>The line's data as JSON text (already redacted and capped by the pod).</summary>
        public string? DataJson { get; set; }
        public DateTime At { get; set; }
        public long Seq { get; set; }
        public string PodName { get; set; } = string.Empty;
        public DateTime ReceivedAt { get; set; }
    }

    /// <summary>One function, one minute, one pod. Rows of the same key add up ($inc); the pods of a minute add up to the tenant numbers.</summary>
    [BsonIgnoreExtraElements]
    public sealed class FunctionMinuteStatEntity
    {
        [BsonId] public string Id { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public DateTime Minute { get; set; }
        public string FunctionId { get; set; } = string.Empty;
        public string PodName { get; set; } = string.Empty;
        public long Count { get; set; }
        public long Errors { get; set; }
        public long ColdStarts { get; set; }
        public long DurationMsSum { get; set; }
        public long DurationMsMax { get; set; }
        /// <summary>
        /// Counts per latency bucket index ("0".."12"; bounds in <see cref="MonitorLimits.LatencyBoundsMs"/>, last = more).
        /// A map, not an array: an upsert's <c>$inc</c> on <c>Histogram.N</c> creates fields of a document.
        /// </summary>
        public Dictionary<string, long> Histogram { get; set; } = [];
        public long BytesIn { get; set; }
        public long BytesOut { get; set; }
        public long RunsDropped { get; set; }
        public long LogsDropped { get; set; }
        public DateTime ReceivedAt { get; set; }
    }

    [BsonIgnoreExtraElements]
    public sealed class FunctionPodEventEntity
    {
        [BsonId] public string Id { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string? Pod { get; set; }
        public string Reason { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public long Count { get; set; }
        public DateTime At { get; set; }
        public DateTime ReceivedAt { get; set; }
    }

    [BsonIgnoreExtraElements]
    public sealed class FunctionAppBuildEntity
    {
        /// <summary>The build id (one build per deploy).</summary>
        [BsonId] public string Id { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string DeployId { get; set; } = string.Empty;
        public string? CommitId { get; set; }
        public string Status { get; set; } = string.Empty;
        public string? Stage { get; set; }
        public string? Hash { get; set; }
        public string? ImageDigest { get; set; }
        public Dictionary<string, double> DurationsMs { get; set; } = [];
        public int ErrorCount { get; set; }
        public int WarningCount { get; set; }
        public List<string> Codes { get; set; } = [];
        /// <summary>The builder report without the lockfile (JSON), from the deploy callback; findings for the UI.</summary>
        public string? ReportJson { get; set; }
        /// <summary>The build log the service sends with the callback (its last 1 MiB), for the deploy detail and download.</summary>
        public string? Log { get; set; }
        /// <summary>The CycloneDX SBOM of the image (JSON, at most 2 MiB), from the callback.</summary>
        public string? SbomJson { get; set; }
        public DateTime? StartedAt { get; set; }
        public DateTime? FinishedAt { get; set; }
        public DateTime ReceivedAt { get; set; }
    }

    [BsonIgnoreExtraElements]
    public sealed class FunctionAppAuditEventEntity
    {
        [BsonId] public string Id { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public DateTime At { get; set; }
        public string? Actor { get; set; }
        public string? DeployId { get; set; }
        /// <summary>Who wrote it: <c>service</c> (blocks-functions) or <c>os</c>.</summary>
        public string Source { get; set; } = string.Empty;
        public Dictionary<string, string> Details { get; set; } = [];
        public DateTime ReceivedAt { get; set; }
    }

    /// <summary>A batch id already stored (dedupe of retried batches).</summary>
    [BsonIgnoreExtraElements]
    public sealed class MonitorBatchMarkEntity
    {
        [BsonId] public string Id { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public DateTime ReceivedAt { get; set; }
    }
}
