using System.Text.Json.Serialization;
using Functions.DomainService.TenantApp.Monitor;

namespace Functions.DomainService.TenantApp.Events
{
    // What the blocks-functions service sends to OS on the Blocks bus (queue ServiceEventQueue; Genesis envelope
    // { Body, Type }). Genesis picks the consumer by the class name, so the three class names are the message Types
    // of the contract (blocks-functions packages/contracts/src/fnsys.ts). Only fields OS uses: no secret, no log, no
    // report text, no lockfile text.

    /// <summary>Names of the service -> OS events queue.</summary>
    public static class ServiceEventQueue
    {
        public const string Name = Workflow.DomainService.Utils.LogicConstants.FunctionServiceEventsQueue;
    }

    /// <summary>The build part of <see cref="FunctionDeployFinished"/>.</summary>
    public sealed class FunctionDeployBuild
    {
        [JsonPropertyName("buildId")] public string BuildId { get; init; } = string.Empty;
        [JsonPropertyName("status")] public string Status { get; init; } = string.Empty;
        [JsonPropertyName("stage"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Stage { get; init; }
        [JsonPropertyName("hash"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Hash { get; init; }
        [JsonPropertyName("imageDigest"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ImageDigest { get; init; }
        [JsonPropertyName("errorCount")] public int ErrorCount { get; init; }
        [JsonPropertyName("warningCount")] public int WarningCount { get; init; }
    }

    /// <summary>
    /// A deploy or rollback ended. The deploy may have started from the console or from a <c>FunctionDeployRequests</c> row,
    /// so OS works from this message alone. When <see cref="LockfileSha256"/> is new, OS reads the lockfile read-only from
    /// the Function BE collection <c>FunctionDeployLockfiles</c> of the tenant's database (no call to the service).
    /// </summary>
    public sealed class FunctionDeployFinished
    {
        [JsonPropertyName("deployId")] public string DeployId { get; init; } = string.Empty;
        [JsonPropertyName("tenantId")] public string TenantId { get; init; } = string.Empty;
        [JsonPropertyName("kind")] public string Kind { get; init; } = string.Empty;

        /// <summary>The commit a deploy built (kind <c>deploy</c>); absent for a rollback.</summary>
        [JsonPropertyName("commitId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? CommitId { get; init; }

        /// <summary>Token <c>sub</c> of who asked (audit actor); absent for a deploy request from the database.</summary>
        [JsonPropertyName("requestedBy"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? RequestedBy { get; init; }

        /// <summary>When the deploy was asked (the service's record <c>createdAt</c>).</summary>
        [JsonPropertyName("requestedAt"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateTime? RequestedAt { get; init; }
        [JsonPropertyName("status")] public string Status { get; init; } = string.Empty;
        [JsonPropertyName("stage"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Stage { get; init; }
        [JsonPropertyName("errorCode"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ErrorCode { get; init; }
        [JsonPropertyName("nodeVersion"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? NodeVersion { get; init; }
        [JsonPropertyName("build"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public FunctionDeployBuild? Build { get; init; }

        /// <summary>SHA-256 (hex) of the lockfile the service holds for this deploy.</summary>
        [JsonPropertyName("lockfileSha256"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? LockfileSha256 { get; init; }
    }

    /// <summary>Pod events, audit events and build records of the service (many tenants).</summary>
    public sealed class FunctionServiceMonitor
    {
        [JsonPropertyName("batchId")] public string BatchId { get; init; } = string.Empty;
        [JsonPropertyName("podEvents")] public IReadOnlyList<PodEventRecord> PodEvents { get; init; } = [];
        [JsonPropertyName("auditEvents")] public IReadOnlyList<AuditEventRecord> AuditEvents { get; init; } = [];
        [JsonPropertyName("builds")] public IReadOnlyList<BuildRecord> Builds { get; init; } = [];
        [JsonPropertyName("droppedItems")] public long DroppedItems { get; init; }
    }

    /// <summary>The minute summaries of one pod. The door set <see cref="TenantId"/> from the verified pod.</summary>
    public sealed class FunctionTenantMinutes
    {
        [JsonPropertyName("batchId")] public string BatchId { get; init; } = string.Empty;
        [JsonPropertyName("tenantId")] public string TenantId { get; init; } = string.Empty;
        [JsonPropertyName("podName")] public string PodName { get; init; } = string.Empty;
        [JsonPropertyName("minutes")] public IReadOnlyList<MinuteSummary> Minutes { get; init; } = [];
        [JsonPropertyName("droppedItems")] public long DroppedItems { get; init; }
        [JsonPropertyName("forgedEvents")] public long ForgedEvents { get; init; }
    }
}
