using System.Text.Json.Serialization;
using DataGateway.Rest.Errors;

namespace DataGateway.Rest.Batch;

/// <summary>The status of one operation's result (data gateway batch spec §6.4).</summary>
public static class BatchResultStatus
{
    /// <summary>It ran and saved (all-or-nothing: and the batch committed).</summary>
    public const string Ok = "OK";

    /// <summary>It ran and failed: <c>httpStatus</c>, <c>errorCode</c>, <c>message</c> and any <c>fieldErrors</c> say how.</summary>
    public const string Failed = "FAILED";

    /// <summary>Each on its own: it did not run, because an operation it references did not succeed (424).</summary>
    public const string DependencyFailed = "DEPENDENCY_FAILED";

    /// <summary>It did not run: after the failing operation (all-or-nothing) or after the first failure with <c>stopOnError</c>.</summary>
    public const string NotRun = "NOT_RUN";

    /// <summary>All-or-nothing: it succeeded, then the batch was undone.</summary>
    public const string RolledBack = "ROLLED_BACK";
}

/// <summary>
/// The answer of <c>POST /api/data/gateway:batch</c> once the request reached the batch (spec §6.4), as
/// <c>application/json</c> in camelCase; a field without a value is left out. <c>errorCode</c>, <c>message</c> and
/// <c>traceId</c> are there only when the batch failed as a whole; <c>results</c> once operations started running.
/// </summary>
public sealed record GatewayBatchResponse(
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("atomic")] bool Atomic)
{
    [JsonPropertyName("errorCode"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ErrorCode { get; init; }

    [JsonPropertyName("message"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; init; }

    [JsonPropertyName("fieldErrors"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<GatewayProblemError>? FieldErrors { get; init; }

    /// <summary>The operation that caused the refusal or the rollback, when one did.</summary>
    [JsonPropertyName("failedOperation"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BatchFailedOperation? FailedOperation { get; init; }

    [JsonPropertyName("traceId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TraceId { get; init; }

    /// <summary>One result per operation, in request order.</summary>
    [JsonPropertyName("results"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<BatchOperationResult>? Results { get; init; }
}

/// <summary>Which operation a failed batch names: its position (from 0) and its <c>id</c>, when it has one.</summary>
public sealed record BatchFailedOperation(
    [property: JsonPropertyName("index")] int Index,
    [property: JsonPropertyName("id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Id);

/// <summary>
/// One operation's result. <c>OK</c> carries <c>itemId</c> (single insert, upsert) or <c>itemIds</c> (array insert),
/// <c>created</c> (upsert) and <c>totalImpactedData</c>; <c>FAILED</c> and <c>DEPENDENCY_FAILED</c> carry
/// <c>httpStatus</c>, <c>errorCode</c>, <c>message</c> and any <c>fieldErrors</c>; <c>ROLLED_BACK</c> and <c>NOT_RUN</c>
/// only the index, id and status.
/// </summary>
public sealed record BatchOperationResult(
    [property: JsonPropertyName("index")] int Index,
    [property: JsonPropertyName("id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Id,
    [property: JsonPropertyName("status")] string Status)
{
    [JsonPropertyName("itemId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ItemId { get; init; }

    [JsonPropertyName("itemIds"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? ItemIds { get; init; }

    [JsonPropertyName("created"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Created { get; init; }

    [JsonPropertyName("totalImpactedData"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? TotalImpactedData { get; init; }

    [JsonPropertyName("httpStatus"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? HttpStatus { get; init; }

    [JsonPropertyName("errorCode"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ErrorCode { get; init; }

    [JsonPropertyName("message"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; init; }

    [JsonPropertyName("fieldErrors"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<GatewayProblemError>? FieldErrors { get; init; }

    /// <summary>The same result reduced to <paramref name="status"/> (<c>ROLLED_BACK</c>, <c>NOT_RUN</c>): index, id and status only.</summary>
    internal BatchOperationResult Only(string status) => new(Index, Id, status);
}
