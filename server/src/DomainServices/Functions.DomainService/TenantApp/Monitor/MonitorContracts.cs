using System.Text.Json;
using System.Text.Json.Serialization;

namespace Functions.DomainService.TenantApp.Monitor
{
    // Shapes of blocks-functions packages/contracts/openapi/os-monitor.yaml (senders: tenant pods and the service).

    public sealed class MonitorRetention
    {
        [JsonPropertyName("liveMinutes")] public int LiveMinutes { get; init; }
        [JsonPropertyName("minuteSummaryDays")] public int MinuteSummaryDays { get; init; }
        [JsonPropertyName("runDays")] public int RunDays { get; init; }
        [JsonPropertyName("runLogDays")] public int RunLogDays { get; init; }
        [JsonPropertyName("podEventDays")] public int PodEventDays { get; init; }
        [JsonPropertyName("buildDays")] public int BuildDays { get; init; }
        [JsonPropertyName("auditEventDays")] public int AuditEventDays { get; init; }
    }

    public sealed class MonitorHealth
    {
        [JsonPropertyName("droppedItems")] public long DroppedItems { get; init; }
        [JsonPropertyName("forgedEvents")] public long ForgedEvents { get; init; }
        [JsonPropertyName("redisErrors")] public long RedisErrors { get; init; }
    }

    public sealed class RunRecord
    {
        [JsonPropertyName("requestId")] public string RequestId { get; init; } = string.Empty;
        [JsonPropertyName("functionId")] public string FunctionId { get; init; } = string.Empty;
        [JsonPropertyName("trigger")] public string Trigger { get; init; } = string.Empty;
        [JsonPropertyName("outcome")] public string Outcome { get; init; } = string.Empty;
        [JsonPropertyName("httpStatus")] public int? HttpStatus { get; init; }
        [JsonPropertyName("errorCode")] public string? ErrorCode { get; init; }
        [JsonPropertyName("durationMs")] public long DurationMs { get; init; }
        [JsonPropertyName("coldStart")] public bool ColdStart { get; init; }
        [JsonPropertyName("bytesIn")] public long BytesIn { get; init; }
        [JsonPropertyName("bytesOut")] public long BytesOut { get; init; }
        [JsonPropertyName("endedAt")] public DateTime EndedAt { get; init; }
        [JsonPropertyName("podName")] public string PodName { get; init; } = string.Empty;
    }

    public sealed class RunLogRecord
    {
        [JsonPropertyName("requestId")] public string RequestId { get; init; } = string.Empty;
        [JsonPropertyName("functionId")] public string FunctionId { get; init; } = string.Empty;
        [JsonPropertyName("level")] public string Level { get; init; } = string.Empty;
        [JsonPropertyName("message")] public string Message { get; init; } = string.Empty;
        [JsonPropertyName("data")] public JsonElement? Data { get; init; }
        [JsonPropertyName("at")] public DateTime At { get; init; }
        [JsonPropertyName("seq")] public long Seq { get; init; }
        [JsonPropertyName("podName")] public string PodName { get; init; } = string.Empty;
    }

    public sealed class MinuteSummary
    {
        [JsonPropertyName("minute")] public DateTime Minute { get; init; }
        [JsonPropertyName("functionId")] public string FunctionId { get; init; } = string.Empty;
        [JsonPropertyName("podName")] public string PodName { get; init; } = string.Empty;
        [JsonPropertyName("count")] public long Count { get; init; }
        [JsonPropertyName("errors")] public long Errors { get; init; }
        [JsonPropertyName("coldStarts")] public long ColdStarts { get; init; }
        [JsonPropertyName("durationMsSum")] public long DurationMsSum { get; init; }
        [JsonPropertyName("durationMsMax")] public long DurationMsMax { get; init; }
        [JsonPropertyName("p50Ms")] public long P50Ms { get; init; }
        [JsonPropertyName("p95Ms")] public long P95Ms { get; init; }
        [JsonPropertyName("histogram")] public IReadOnlyList<long> Histogram { get; init; } = [];
        [JsonPropertyName("bytesIn")] public long BytesIn { get; init; }
        [JsonPropertyName("bytesOut")] public long BytesOut { get; init; }
        [JsonPropertyName("runsDropped")] public long RunsDropped { get; init; }
        [JsonPropertyName("logsDropped")] public long LogsDropped { get; init; }
    }

    public sealed class TenantMonitorBatch
    {
        [JsonPropertyName("batchId")] public string BatchId { get; init; } = string.Empty;
        [JsonPropertyName("podName")] public string PodName { get; init; } = string.Empty;
        [JsonPropertyName("sentAt")] public DateTime SentAt { get; init; }
        [JsonPropertyName("retention")] public MonitorRetention? Retention { get; init; }
        [JsonPropertyName("runs")] public IReadOnlyList<RunRecord> Runs { get; init; } = [];
        [JsonPropertyName("logs")] public IReadOnlyList<RunLogRecord> Logs { get; init; } = [];
        [JsonPropertyName("minutes")] public IReadOnlyList<MinuteSummary> Minutes { get; init; } = [];
        [JsonPropertyName("health")] public MonitorHealth? Health { get; init; }
    }

    public sealed class PodEventRecord
    {
        [JsonPropertyName("eventId")] public string EventId { get; init; } = string.Empty;
        [JsonPropertyName("tenantId")] public string TenantId { get; init; } = string.Empty;
        [JsonPropertyName("kind")] public string Kind { get; init; } = string.Empty;
        [JsonPropertyName("pod")] public string? Pod { get; init; }
        [JsonPropertyName("reason")] public string Reason { get; init; } = string.Empty;
        [JsonPropertyName("message")] public string Message { get; init; } = string.Empty;
        [JsonPropertyName("count")] public long Count { get; init; }
        [JsonPropertyName("at")] public DateTime At { get; init; }
    }

    public sealed class AuditEventRecord
    {
        [JsonPropertyName("eventId")] public string EventId { get; init; } = string.Empty;
        [JsonPropertyName("tenantId")] public string TenantId { get; init; } = string.Empty;
        [JsonPropertyName("type")] public string Type { get; init; } = string.Empty;
        [JsonPropertyName("at")] public DateTime At { get; init; }
        [JsonPropertyName("actor")] public string? Actor { get; init; }
        [JsonPropertyName("deployId")] public string? DeployId { get; init; }
        [JsonPropertyName("details")] public Dictionary<string, JsonElement> Details { get; init; } = [];
    }

    public sealed class BuildRecord
    {
        [JsonPropertyName("deployId")] public string DeployId { get; init; } = string.Empty;
        [JsonPropertyName("tenantId")] public string TenantId { get; init; } = string.Empty;
        [JsonPropertyName("buildId")] public string BuildId { get; init; } = string.Empty;
        [JsonPropertyName("commitId")] public string? CommitId { get; init; }
        [JsonPropertyName("status")] public string Status { get; init; } = string.Empty;
        [JsonPropertyName("stage")] public string? Stage { get; init; }
        [JsonPropertyName("hash")] public string? Hash { get; init; }
        [JsonPropertyName("imageDigest")] public string? ImageDigest { get; init; }
        [JsonPropertyName("durationsMs")] public Dictionary<string, double> DurationsMs { get; init; } = [];
        [JsonPropertyName("errorCount")] public int ErrorCount { get; init; }
        [JsonPropertyName("warningCount")] public int WarningCount { get; init; }
        [JsonPropertyName("codes")] public IReadOnlyList<string> Codes { get; init; } = [];
        [JsonPropertyName("startedAt")] public DateTime StartedAt { get; init; }
        [JsonPropertyName("finishedAt")] public DateTime FinishedAt { get; init; }
    }

    public sealed class ServiceMonitorBatch
    {
        [JsonPropertyName("batchId")] public string BatchId { get; init; } = string.Empty;
        [JsonPropertyName("replica")] public string Replica { get; init; } = string.Empty;
        [JsonPropertyName("sentAt")] public DateTime SentAt { get; init; }
        [JsonPropertyName("retention")] public MonitorRetention? Retention { get; init; }
        [JsonPropertyName("podEvents")] public IReadOnlyList<PodEventRecord> PodEvents { get; init; } = [];
        [JsonPropertyName("auditEvents")] public IReadOnlyList<AuditEventRecord> AuditEvents { get; init; } = [];
        [JsonPropertyName("builds")] public IReadOnlyList<BuildRecord> Builds { get; init; } = [];
        [JsonPropertyName("health")] public MonitorHealth? Health { get; init; }
    }
}
