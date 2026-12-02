using Blocks.Genesis.DataAccess.Evaluation;
using DataGateway.DomainService.Gateway;

namespace DataGateway.Rest.Batch;

/// <summary>
/// Why one operation failed: its answer (status, code, the caller's message, field errors), as its single route would
/// give it, and for the request log the failure kind and the internal message.
/// </summary>
internal sealed record BatchOperationFailure(
    int Status,
    string Code,
    string Message,
    IReadOnlyList<GatewayFieldError>? FieldErrors,
    string LogKind,
    string LogMessage);

/// <summary>Thrown out of an all-or-nothing attempt when operation <see cref="Index"/> failed, so the transaction aborts without a retry.</summary>
internal sealed class BatchOperationFailedException(int index)
    : Exception($"Batch operation {index} failed; the transaction is aborted.")
{
    public int Index { get; } = index;
}

/// <summary>
/// One batch on its way through: the request, its references and schemas, and the results of the current attempt
/// (all-or-nothing runs one attempt per transaction try; the results are always the last attempt's).
/// </summary>
internal sealed class BatchRun
{
    private readonly Dictionary<string, int> _indexById = new(StringComparer.Ordinal);
    private readonly Dictionary<int, BatchOperationFailure> _failures = [];

    public BatchRun(
        BatchRequest request,
        IReadOnlyList<IReadOnlyList<BatchReference>> references,
        IReadOnlyDictionary<string, EntityModel> entities)
    {
        Request = request;
        References = references;
        Entities = entities;
        foreach (var operation in request.Operations.Where(operation => operation.Id is not null))
            _indexById[operation.Id!] = operation.Index;
        Results = NotRun();
    }

    public BatchRequest Request { get; }

    public IReadOnlyList<IReadOnlyList<BatchReference>> References { get; }

    public IReadOnlyDictionary<string, EntityModel> Entities { get; }

    /// <summary>The current attempt's results, one per operation; <c>NOT_RUN</c> until an operation has run.</summary>
    public BatchOperationResult[] Results { get; private set; }

    /// <summary>How many times the operations started running: once, or once per transaction try.</summary>
    public int Attempts { get; private set; }

    /// <summary>The operation running now; null between operations. Tells which operation a transaction failure hit.</summary>
    public int? Running { get; set; }

    /// <summary>Starts an attempt from scratch: every result <c>NOT_RUN</c>, nothing running, no failure.</summary>
    public void StartAttempt()
    {
        Attempts++;
        Results = NotRun();
        Running = null;
        _failures.Clear();
    }

    public void Failed(int index, BatchOperationFailure failure) => _failures[index] = failure;

    public BatchOperationFailure? FailureOf(int index) => _failures.GetValueOrDefault(index);

    /// <summary>The ItemId a <c>$ref</c> stands for: the target's <c>itemId</c>, or its <paramref name="position"/>th <c>itemIds</c> entry.</summary>
    public string Resolve(string targetId, int? position) =>
        Referenced(targetId, position) ?? throw new InvalidOperationException($"Operation '{targetId}' has no ItemId to reference.");

    /// <summary>
    /// The id of the first operation <paramref name="index"/> references that did not succeed or has no such ItemId; null
    /// when every target is there.
    /// </summary>
    public string? UnavailableTarget(int index) =>
        References[index].FirstOrDefault(reference => Referenced(reference.TargetId, reference.Position) is null)?.TargetId;

    private string? Referenced(string targetId, int? position)
    {
        var target = Results[_indexById[targetId]];
        if (target.Status != BatchResultStatus.Ok)
            return null;
        if (position is not { } n)
            return target.ItemId;
        return target.ItemIds is { } ids && n < ids.Count ? ids[n] : null;
    }

    private BatchOperationResult[] NotRun() =>
        Request.Operations.Select(operation => new BatchOperationResult(operation.Index, operation.Id, BatchResultStatus.NotRun)).ToArray();
}
