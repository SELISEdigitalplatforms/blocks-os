using System.Text.Json;
using System.Text.Json.Serialization;

namespace Functions.DomainService.TenantApp.Monitor
{
    // Records inside the bus messages of the service (blocks-functions packages/contracts/src/monitor.ts; messages in ../Events/ServiceEvents.cs).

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

    public sealed class PodEventRecord
    {
        [JsonPropertyName("eventId")] public string EventId { get; init; } = string.Empty;
        [JsonPropertyName("tenantId")] public string TenantId { get; init; } = string.Empty;
        [JsonPropertyName("kind")] public string Kind { get; init; } = string.Empty;
        [JsonPropertyName("pod"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Pod { get; init; }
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
        [JsonPropertyName("actor"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Actor { get; init; }
        [JsonPropertyName("deployId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? DeployId { get; init; }
        [JsonPropertyName("details")] public Dictionary<string, JsonElement> Details { get; init; } = [];
    }

    public sealed class BuildRecord
    {
        [JsonPropertyName("deployId")] public string DeployId { get; init; } = string.Empty;
        [JsonPropertyName("tenantId")] public string TenantId { get; init; } = string.Empty;
        [JsonPropertyName("buildId")] public string BuildId { get; init; } = string.Empty;
        [JsonPropertyName("commitId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? CommitId { get; init; }
        [JsonPropertyName("status")] public string Status { get; init; } = string.Empty;
        [JsonPropertyName("stage"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Stage { get; init; }
        [JsonPropertyName("hash"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Hash { get; init; }
        [JsonPropertyName("imageDigest"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ImageDigest { get; init; }
        [JsonPropertyName("durationsMs")] public Dictionary<string, double> DurationsMs { get; init; } = [];
        [JsonPropertyName("errorCount")] public int ErrorCount { get; init; }
        [JsonPropertyName("warningCount")] public int WarningCount { get; init; }
        [JsonPropertyName("codes")] public IReadOnlyList<string> Codes { get; init; } = [];
        [JsonPropertyName("startedAt")] public DateTime StartedAt { get; init; }
        [JsonPropertyName("finishedAt")] public DateTime FinishedAt { get; init; }
    }
}
