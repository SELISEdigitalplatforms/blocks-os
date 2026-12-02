using DataGateway.DomainService.Gateway;
using DataGateway.Rest.Errors;
using Microsoft.AspNetCore.Http;

namespace DataGateway.Rest.Batch;

/// <summary>The batch answers of spec §6.4: their status, body and the results a failure leaves.</summary>
internal static class BatchAnswers
{
    /// <summary>The exact answer to an all-or-nothing batch on a data source without transactions (spec §6.4).</summary>
    public const string AtomicNotSupportedMessage =
        "all-or-nothing needs a replica set; send atomic: false, or run your MongoDB as a replica set";

    /// <summary>The exact answer to a commit whose outcome stayed unknown (D8).</summary>
    public const string OutcomeUnknownMessage = "The batch's outcome is unknown; check the data before retrying.";

    public const string ConflictMessage = "The batch kept conflicting with other writes and was not saved; send it again.";
    public const string TimeoutMessage = "The batch ran longer than one transaction may last and was not saved.";
    public const string TooLargeMessage = "The batch is too large for one transaction and was not saved; split it into smaller batches.";

    public static IReadOnlyList<GatewayProblemError>? ProblemErrors(IReadOnlyList<GatewayFieldError>? errors) =>
        errors is { Count: > 0 } ? errors.Select(e => new GatewayProblemError(e.Field, e.Message, e.ValidationType)).ToList() : null;

    /// <summary>A batch that failed as a whole: its code, message and trace id, and nothing else yet.</summary>
    public static GatewayBatchResponse Error(HttpContext http, bool atomic, string code, string message) =>
        new(Success: false, atomic)
        {
            ErrorCode = code,
            Message = message,
            TraceId = GatewayProblemMapper.TraceId(http),
        };

    /// <summary>A batch refused before anything ran: no results.</summary>
    public static RestResult Refused(HttpContext http, bool atomic, BatchRefusalException refusal) =>
        new(refusal.Status, Error(http, atomic, refusal.Code, refusal.Message) with
        {
            FieldErrors = refusal.FieldError is { } error ? ProblemErrors([error]) : null,
            FailedOperation = refusal.OperationIndex is { } index ? new BatchFailedOperation(index, refusal.OperationId) : null,
        });

    /// <summary>
    /// The results of an all-or-nothing batch that was undone: what had succeeded is <c>ROLLED_BACK</c>, the failed
    /// operation keeps its <c>FAILED</c> result, what never ran stays <c>NOT_RUN</c>.
    /// </summary>
    public static IReadOnlyList<BatchOperationResult> RolledBack(IEnumerable<BatchOperationResult> results) =>
        results.Select(result => result.Status == BatchResultStatus.Ok ? result.Only(BatchResultStatus.RolledBack) : result).ToList();

    /// <summary>An operation's failure as the batch's own: its status, code, message and field errors, naming it.</summary>
    public static GatewayBatchResponse OperationFailed(
        HttpContext http, BatchOperation operation, BatchOperationFailure failure, IReadOnlyList<BatchOperationResult> results) =>
        Error(http, atomic: true, failure.Code, failure.Message) with
        {
            FieldErrors = ProblemErrors(failure.FieldErrors),
            FailedOperation = new BatchFailedOperation(operation.Index, operation.Id),
            Results = results,
        };

    /// <summary>Each on its own: the result of an operation whose <c>$ref</c> target did not succeed (424, never the response's status).</summary>
    public static BatchOperationResult DependencyFailed(BatchOperation operation, string targetId) =>
        new(operation.Index, operation.Id, BatchResultStatus.DependencyFailed)
        {
            HttpStatus = StatusCodes.Status424FailedDependency,
            ErrorCode = GatewayProblemMapper.DependencyFailedCode,
            Message = $"Operation '{targetId}' that this operation references did not succeed.",
        };
}
