using System.Text.Json;
using Blocks.Genesis.DataAccess.Evaluation;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.Rest.Errors;
using DataGateway.Rest.Logging;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DataGateway.Rest.Batch;

/// <summary>
/// <c>POST /api/data/gateway:batch</c> (data gateway batch spec §6). The checks run before anything is written, the
/// first failure answering: the caller, tenant and rate limit (the problem shape, as the single routes; the batch counts
/// as one request), the structure
/// (<see cref="BatchRequestReader"/>, 400 <c>INVALID_BATCH</c>), the <c>$ref</c>s (<see cref="BatchReferences"/>, 400
/// <c>INVALID_REF</c>), each distinct schema loaded once (404 <c>NOT_FOUND</c>, 401 when anonymous), and for an
/// all-or-nothing batch the data source's support for transactions (501 <c>ATOMIC_NOT_SUPPORTED</c>). The operations
/// then run in order (<see cref="BatchOperationExecutor"/>) on the data source pinned for the whole batch
/// (<see cref="IGatewayTransactions.RunPinnedAsync{T}"/>):
/// <list type="bullet">
/// <item>all or nothing, in one transaction (<see cref="IGatewayTransactions.RunAtomicAsync{T}"/>): a failed
/// operation aborts it and answers with its status, naming it, the earlier ones <c>ROLLED_BACK</c> and the later
/// <c>NOT_RUN</c>; a transaction failure answers 409, 408 or 413 alike, or 500 <c>TRANSACTION_OUTCOME_UNKNOWN</c> when
/// the commit could not be confirmed (D8);</item>
/// <item>each on its own: every operation answers for itself, 207 when any did not succeed; an operation whose
/// <c>$ref</c> target did not succeed is <c>DEPENDENCY_FAILED</c>, and with <c>stopOnError</c> everything after the
/// first failure is <c>NOT_RUN</c>.</item>
/// </list>
/// Every batch leaves one request-log entry (<see cref="BatchRequestLog"/>).
/// </summary>
public sealed class GatewayBatchService : IGatewayBatchService
{
    private const string UnexpectedFailureLog = "REST batch failed unexpectedly";

    private readonly GatewayOperationSteps _steps;
    private readonly IGatewayTransactions _transactions;
    private readonly ILogger<GatewayBatchService> _logger;
    private readonly BatchOperationExecutor _executor;

    public GatewayBatchService(
        IGatewayDataEngine engine,
        GatewayOperationSteps steps,
        IGatewayTransactions transactions,
        ILogger<GatewayBatchService> logger)
    {
        ArgumentNullException.ThrowIfNull(engine);
        _steps = steps ?? throw new ArgumentNullException(nameof(steps));
        _transactions = transactions ?? throw new ArgumentNullException(nameof(transactions));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _executor = new BatchOperationExecutor(engine, _steps, _logger);
    }

    public async Task<RestResult> RunAsync(HttpContext http, JsonElement body)
    {
        ArgumentNullException.ThrowIfNull(http);
        var log = BatchRequestLog.Begin(http, body);
        try
        {
            return await RunLoggedAsync(http, body, log);
        }
        finally
        {
            log.Finish();
        }
    }

    private async Task<RestResult> RunLoggedAsync(HttpContext http, JsonElement body, BatchRequestLog log)
    {
        GatewayCaller caller;
        try
        {
            caller = await GatewayOperationSteps.AuthenticateAsync(http);
        }
        catch (Exception ex)
        {
            return PipelineRefused(http, ex, log);
        }

        var atomic = BatchRequestReader.RequestedAtomic(body);
        BatchRun run;
        try
        {
            run = await PrepareAsync(caller, body, log);
        }
        catch (BatchRefusalException refusal)
        {
            return Refused(http, atomic, refusal, attempts: 0, log);
        }
        catch (Exception ex)
        {
            return Unexpected(http, atomic, run: null, ex, log);
        }

        return run.Request.Atomic ? await RunAtomicAsync(http, run, log) : await RunEachAsync(http, run, log);
    }

    /// <summary>Steps 2 to 4 of the pre-checks: structure, references, schemas. Nothing is written by any of them.</summary>
    private async Task<BatchRun> PrepareAsync(GatewayCaller caller, JsonElement body, BatchRequestLog log)
    {
        var request = BatchRequestReader.Read(body, _steps.Limits);
        log.UseRequest(request);
        var references = BatchReferences.Validate(request);

        log.SchemasChecked();
        var entities = new Dictionary<string, EntityModel>(StringComparer.Ordinal);
        foreach (var operation in request.Operations.Where(operation => !entities.ContainsKey(operation.Schema)))
        {
            entities[operation.Schema] = await LoadEntityAsync(caller, operation);
            log.UseEntity(operation.Schema, entities[operation.Schema]);
        }
        return new BatchRun(request, references, entities);
    }

    /// <summary>A schema, loaded with the single routes' rule: unknown is 404 for a signed-in caller, 401 for an anonymous one.</summary>
    private async Task<EntityModel> LoadEntityAsync(GatewayCaller caller, BatchOperation operation)
    {
        try
        {
            return await _steps.LoadEntityAsync(caller, operation.Schema);
        }
        catch (GatewayException ex)
        {
            var (status, code, message, _) = GatewayProblemMapper.Classify(ex);
            throw new BatchRefusalException(status, code, message, operationIndex: operation.Index, operationId: operation.Id);
        }
    }

    // ---- all or nothing ----

    private async Task<RestResult> RunAtomicAsync(HttpContext http, BatchRun run, BatchRequestLog log)
    {
        try
        {
            await _transactions.RunPinnedAsync(async () =>
            {
                // Topology after the schema checks (spec §6.3 step 5), on the pinned data source.
                if (await _transactions.CheckAtomicSupportAsync(CancellationToken.None) == AtomicBatchSupport.NotAvailable)
                    throw NotSupported();
                return await _transactions.RunAtomicAsync(_ => AttemptAsync(http, run), CancellationToken.None);
            });
        }
        catch (BatchRefusalException refusal)
        {
            return Refused(http, atomic: true, refusal, run.Attempts, log);
        }
        catch (BatchOperationFailedException failed)
        {
            return OperationRolledBack(http, run, failed.Index, log);
        }
        catch (GatewayTransactionException ex)
        {
            return TransactionFailed(http, run, ex, log);
        }
        catch (Exception ex)
        {
            return Unexpected(http, atomic: true, run, ex, log);
        }

        log.Ended(GatewayBatchOutcome.Committed, run.Attempts, run.Results, rowsSaved: true);
        return new RestResult(StatusCodes.Status200OK, new GatewayBatchResponse(Success: true, Atomic: true) { Results = run.Results });
    }

    /// <summary>One try of the transaction: the operations in order, the first failure aborting it.</summary>
    private async Task<bool> AttemptAsync(HttpContext http, BatchRun run)
    {
        run.StartAttempt();
        foreach (var operation in run.Request.Operations)
        {
            run.Running = operation.Index;
            var result = await _executor.RunAsync(http, run, operation);
            run.Results[operation.Index] = result;
            if (result.Status == BatchResultStatus.Failed)
                throw new BatchOperationFailedException(operation.Index);
        }
        run.Running = null;
        return true;
    }

    private static BatchRefusalException NotSupported() =>
        new(StatusCodes.Status501NotImplemented, GatewayProblemMapper.AtomicNotSupportedCode, BatchAnswers.AtomicNotSupportedMessage);

    private static RestResult OperationRolledBack(HttpContext http, BatchRun run, int index, BatchRequestLog log)
    {
        var operation = run.Request.Operations[index];
        var failure = run.FailureOf(index)!;
        var results = BatchAnswers.RolledBack(run.Results);
        log.Failed(failure.LogKind, failure.Code, failure.LogMessage);
        log.Ended(GatewayBatchOutcome.RolledBack, run.Attempts, results, rowsSaved: false);
        return new RestResult(failure.Status, BatchAnswers.OperationFailed(http, operation, failure, results));
    }

    private RestResult TransactionFailed(HttpContext http, BatchRun run, GatewayTransactionException ex, BatchRequestLog log) => ex.Kind switch
    {
        GatewayTransactionFailure.NotSupported => Refused(http, atomic: true, NotSupported(), run.Attempts, log),
        GatewayTransactionFailure.CommitUnknown => OutcomeUnknown(http, run, ex, log),
        GatewayTransactionFailure.Conflict => Aborted(http, run,
            AsFailure(ex, StatusCodes.Status409Conflict, GatewayProblemMapper.TransactionConflictCode, BatchAnswers.ConflictMessage), log),
        GatewayTransactionFailure.Timeout => Aborted(http, run,
            AsFailure(ex, StatusCodes.Status408RequestTimeout, GatewayProblemMapper.TransactionTimeoutCode, BatchAnswers.TimeoutMessage), log),
        _ => Aborted(http, run,
            AsFailure(ex, StatusCodes.Status413PayloadTooLarge, GatewayProblemMapper.TransactionTooLargeCode, BatchAnswers.TooLargeMessage), log),
    };

    /// <summary>A transaction failure as the failure of the operation it hit; the log keeps the store's own message.</summary>
    private static BatchOperationFailure AsFailure(GatewayTransactionException ex, int status, string code, string message) =>
        new(status, code, message, FieldErrors: null, GatewayFailureKind.BadRequest, ex.Message);

    /// <summary>
    /// A transaction that failed as a whole (conflict, lifetime, size): the operation running then, if any, is
    /// <c>FAILED</c> with the batch's status and named; the rest is undone or never ran.
    /// </summary>
    private static RestResult Aborted(HttpContext http, BatchRun run, BatchOperationFailure failure, BatchRequestLog log)
    {
        log.Failed(failure.LogKind, failure.Code, failure.LogMessage);
        if (run.Running is not { } index)
        {
            var undone = BatchAnswers.RolledBack(run.Results);
            log.Ended(GatewayBatchOutcome.RolledBack, run.Attempts, undone, rowsSaved: false);
            return new RestResult(failure.Status, BatchAnswers.Error(http, atomic: true, failure.Code, failure.Message) with { Results = undone });
        }

        var operation = run.Request.Operations[index];
        run.Results[index] = BatchOperationExecutor.FailedResult(operation, failure);
        var results = BatchAnswers.RolledBack(run.Results);
        log.Ended(GatewayBatchOutcome.RolledBack, run.Attempts, results, rowsSaved: false);
        return new RestResult(failure.Status, BatchAnswers.OperationFailed(http, operation, failure, results));
    }

    /// <summary>D8: the commit could not be confirmed. Nothing but the code and message is answered; the log keeps the lines.</summary>
    private RestResult OutcomeUnknown(HttpContext http, BatchRun run, GatewayTransactionException ex, BatchRequestLog log)
    {
        _logger.LogError(ex, "REST batch commit outcome is unknown");
        log.Failed(GatewayFailureKind.Unhandled, GatewayProblemMapper.TransactionOutcomeUnknownCode, ex.Message);
        log.Ended(GatewayBatchOutcome.Unknown, run.Attempts, run.Results, rowsSaved: false);
        return new RestResult(StatusCodes.Status500InternalServerError,
            BatchAnswers.Error(http, atomic: true, GatewayProblemMapper.TransactionOutcomeUnknownCode, BatchAnswers.OutcomeUnknownMessage));
    }

    // ---- each on its own ----

    private async Task<RestResult> RunEachAsync(HttpContext http, BatchRun run, BatchRequestLog log)
    {
        try
        {
            await _transactions.RunPinnedAsync(() => RunInOrderAsync(http, run));
        }
        catch (Exception ex)
        {
            return Unexpected(http, atomic: false, run, ex, log);
        }

        var results = run.Results;
        var failed = results.Count(r => r.Status is BatchResultStatus.Failed or BatchResultStatus.DependencyFailed);
        if (failed == 0)
        {
            log.Ended(GatewayBatchOutcome.Completed, run.Attempts, results, rowsSaved: true);
            return new RestResult(StatusCodes.Status200OK, new GatewayBatchResponse(Success: true, Atomic: false) { Results = results });
        }

        var first = Array.Find(results, r => r.Status == BatchResultStatus.Failed);
        var failure = first is null ? null : run.FailureOf(first.Index);
        log.Failed(failure?.LogKind ?? GatewayFailureKind.BadRequest, failure?.Code ?? GatewayProblemMapper.DependencyFailedCode,
            $"{failed} of {results.Length} operations failed");
        log.Ended(GatewayBatchOutcome.Partial, run.Attempts, results, rowsSaved: true);
        return new RestResult(StatusCodes.Status207MultiStatus, new GatewayBatchResponse(Success: false, Atomic: false) { Results = results });
    }

    private async Task<bool> RunInOrderAsync(HttpContext http, BatchRun run)
    {
        run.StartAttempt();
        var stopped = false;
        foreach (var operation in run.Request.Operations)
        {
            if (stopped)
                continue;
            if (run.UnavailableTarget(operation.Index) is { } target)
            {
                run.Results[operation.Index] = BatchAnswers.DependencyFailed(operation, target);
                continue;
            }

            run.Running = operation.Index;
            var result = await _executor.RunAsync(http, run, operation);
            run.Results[operation.Index] = result;
            run.Running = null;
            stopped = run.Request.StopOnError && result.Status == BatchResultStatus.Failed;
        }
        return true;
    }

    // ---- refusals and unexpected failures ----

    private static string OutcomeOfUnexpected(bool atomic, int attempts, IReadOnlyList<BatchOperationResult>? results)
    {
        if (attempts == 0)
            return GatewayBatchOutcome.Refused;
        if (atomic)
            return GatewayBatchOutcome.RolledBack;
        return results is null ? GatewayBatchOutcome.Refused : GatewayBatchOutcome.Partial;
    }

    /// <summary>A refusal before the batch is read (no blocks key, no tenant, over the rate limit): the single routes' problem answer.</summary>
    private RestResult PipelineRefused(HttpContext http, Exception ex, BatchRequestLog log)
    {
        var result = GatewayProblemMapper.Map(ex, http);
        if (result.StatusCode >= StatusCodes.Status500InternalServerError)
            _logger.LogError(ex, UnexpectedFailureLog);
        log.Failed(RestOperationLog.KindFor(ex, result.StatusCode), (result.Body as GatewayProblem)?.Code ?? string.Empty, ex.Message);
        log.Ended(GatewayBatchOutcome.Refused, attempts: 0, results: null, rowsSaved: false);
        return result;
    }

    private static RestResult Refused(HttpContext http, bool atomic, BatchRefusalException refusal, int attempts, BatchRequestLog log)
    {
        log.Failed(RestOperationLog.KindFor(refusal.Status), refusal.Code, refusal.Message);
        log.Ended(GatewayBatchOutcome.Refused, attempts, results: null, rowsSaved: false);
        return BatchAnswers.Refused(http, atomic, refusal);
    }

    /// <summary>
    /// Anything else. While an all-or-nothing operation ran, that operation fails with a 500 (and the rest is undone);
    /// otherwise the batch answers 500 <c>INTERNAL_ERROR</c>, which always means nothing was written by it as a whole,
    /// with the results of a batch whose operations each ran on their own.
    /// </summary>
    private RestResult Unexpected(HttpContext http, bool atomic, BatchRun? run, Exception ex, BatchRequestLog log)
    {
        if (atomic && run?.Running is { } index)
        {
            // A store failure the transaction did not classify: the operation's 500, as its single route would answer.
            var operation = run.Request.Operations[index];
            var name = RestRouteNames.OperationName(operation.RestOperation, operation.Schema);
            return Aborted(http, run, _executor.Failure(ex, run.Entities[operation.Schema], name, index), log);
        }

        _logger.LogError(ex, UnexpectedFailureLog);
        log.Failed(GatewayFailureKind.Unhandled, GatewayProblemMapper.InternalErrorCode, ex.Message);
        var attempts = run?.Attempts ?? 0;
        var results = attempts > 0 && !atomic ? run!.Results : null;
        log.Ended(OutcomeOfUnexpected(atomic, attempts, results), attempts, results, rowsSaved: !atomic);
        return new RestResult(StatusCodes.Status500InternalServerError,
            BatchAnswers.Error(http, atomic, GatewayProblemMapper.InternalErrorCode, GatewayProblemMapper.InternalErrorDetail) with { Results = results });
    }
}
