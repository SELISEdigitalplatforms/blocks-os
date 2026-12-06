using System.Text.Json.Serialization;

namespace Functions.DomainService.TenantApp.RunGrants
{
    // Run grants over the Blocks Redis (blocks-functions packages/contracts/src/fnsys.ts): the service door adds a request
    // to a stream, an OS Worker answers it into a list the door waits on. No HTTP call from the Function side to OS.

    /// <summary>Key names and limits of the run grant request and reply. Every key starts with <c>fnsys:</c>.</summary>
    public static class RunGrantBus
    {
        public const string RequestStream = "fnsys:rungrant:req";

        /// <summary>The one field of a stream entry: the JSON request.</summary>
        public const string RequestField = "d";

        /// <summary>Consumer group of the OS Workers.</summary>
        public const string Group = "os";

        public const string TokenOp = "token";
        public const string ReleaseOp = "release";

        /// <summary>A reply list lives this long (the door waits 10 seconds).</summary>
        public static readonly TimeSpan ReplyTtl = TimeSpan.FromSeconds(30);

        /// <summary>The "seen" marker of a request id lives this long.</summary>
        public static readonly TimeSpan SeenTtl = TimeSpan.FromSeconds(120);

        /// <summary>A pending entry nobody acknowledged for this long is taken over by another replica.</summary>
        public static readonly TimeSpan ClaimIdle = TimeSpan.FromSeconds(30);

        public static string ReplyKey(string requestId) => $"fnsys:rungrant:rep:{requestId}";

        public static string SeenKey(string requestId) => $"fnsys:rungrant:seen:{requestId}";
    }

    /// <summary>The request in field <c>d</c>. <c>tenantId</c> is the door's verified pod identity.</summary>
    public sealed class RunGrantBusRequest
    {
        [JsonPropertyName("requestId")] public string? RequestId { get; init; }
        [JsonPropertyName("op")] public string? Op { get; init; }
        [JsonPropertyName("tenantId")] public string? TenantId { get; init; }
        [JsonPropertyName("runId")] public string? RunId { get; init; }
        [JsonPropertyName("functionId")] public string? FunctionId { get; init; }
        [JsonPropertyName("attempt")] public int? Attempt { get; init; }
        [JsonPropertyName("expiresAt")] public DateTimeOffset? ExpiresAt { get; init; }
    }

    /// <summary>The reply: only the fields the old HTTP route answered.</summary>
    public sealed class RunGrantBusReply
    {
        [JsonPropertyName("status")] public int Status { get; init; }

        [JsonPropertyName("token"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Token { get; init; }
    }
}
