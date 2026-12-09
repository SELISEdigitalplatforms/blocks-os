using System.Text.Json;
using Blocks.Genesis;
using Blocks.Genesis.DataAccess;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.Rest.Errors;
using DataGateway.Rest.Logging;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DataGateway.Rest.Batch;

/// <summary>
/// Runs one batch operation as its single route runs (spec §6.5): the access gate (an upsert needs write and edit) and
/// the cross-schema lookups, then its <c>$ref</c>s replaced, the body read with the same readers and limits, the
/// column-rule guard, the non-empty <c>where</c>, and the engine call: insert object → <c>InsertAsync</c>; array →
/// <c>InsertManyAsync</c>; update → <c>UpdateManyAsync</c> and delete → <c>DeleteManyAsync</c>, both bound by the read
/// rules; upsert → <c>UpsertAsync</c> with the <c>PUT</c> body rules. An update or delete that matches no record the
/// caller may touch fails 404 <c>NOT_FOUND</c> with the engine's message (D7), unlike the bulk routes' 200 (R33).
/// </summary>
internal sealed class BatchOperationExecutor(IGatewayDataEngine engine, GatewayOperationSteps steps, ILogger logger)
{
    private const string UnexpectedFailureLog = "REST batch operation {Index} ({OperationName}) failed unexpectedly";

    /// <summary>
    /// The operation's result: <c>OK</c>, or <c>FAILED</c> for a refusal (recorded on <paramref name="run"/>). In an
    /// all-or-nothing batch anything else (a store error) is thrown, for the transaction to classify; each on its own,
    /// it is a <c>FAILED</c> 500 as its single route would answer.
    /// </summary>
    public async Task<BatchOperationResult> RunAsync(HttpContext http, BatchRun run, BatchOperation operation)
    {
        var entity = run.Entities[operation.Schema];
        var name = RestRouteNames.OperationName(operation.RestOperation, operation.Schema);
        try
        {
            return await ExecuteAsync(http, run, operation, entity, name);
        }
        catch (Exception caught) when (!run.Request.Atomic || IsRefusal(caught))
        {
            var failure = Failure(caught, entity, name, operation.Index);
            run.Failed(operation.Index, failure);
            return FailedResult(operation, failure);
        }
    }

    /// <summary>A refusal of the operation itself (the caller's 4xx), as opposed to a store or other unexpected failure.</summary>
    internal static bool IsRefusal(Exception ex) =>
        ex is not GatewayTransactionException
        && (ex is AccessCheckFailedException || GatewayProblemMapper.Classify(ex).Status < StatusCodes.Status500InternalServerError);

    /// <summary>The failure of an operation, answered as its single route would answer it; a 500 is logged as an error.</summary>
    internal BatchOperationFailure Failure(Exception caught, EntityModel? entity, string operationName, int index)
    {
        var ex = caught is AccessCheckFailedException failed ? steps.AccessCheckFailed(failed, entity, operationName) : caught;
        var (status, code, message, errors) = GatewayProblemMapper.Classify(ex);
        if (status >= StatusCodes.Status500InternalServerError)
            logger.LogError(ex, UnexpectedFailureLog, index, LogMasking.OneLine(operationName));
        return new BatchOperationFailure(status, code, message, errors, RestOperationLog.KindFor(ex, status), ex.Message);
    }

    internal static BatchOperationResult FailedResult(BatchOperation operation, BatchOperationFailure failure) =>
        new(operation.Index, operation.Id, BatchResultStatus.Failed)
        {
            HttpStatus = failure.Status,
            ErrorCode = failure.Code,
            Message = failure.Message,
            FieldErrors = BatchAnswers.ProblemErrors(failure.FieldErrors),
        };

    private async Task<BatchOperationResult> ExecuteAsync(HttpContext http, BatchRun run, BatchOperation operation, EntityModel entity, string name)
    {
        var model = await steps.AuthorizeAsync(http, operation.RestOperation, entity, CancellationToken.None);
        var where = Substituted(run, operation, operation.Where);
        var input = Substituted(run, operation, operation.Input);
        return operation.Kind switch
        {
            BatchOperationKind.Insert when operation.IsArrayInsert => await InsertManyAsync(operation, model, name, input!.Value),
            BatchOperationKind.Insert => await InsertAsync(operation, model, name, input!.Value),
            BatchOperationKind.Update => await UpdateAsync(operation, model, name, where!.Value, input!.Value),
            BatchOperationKind.Upsert => await UpsertAsync(operation, model, name, ItemIdOf(run, operation), input!.Value),
            _ => await DeleteAsync(operation, model, name, where!.Value),
        };
    }

    /// <summary>The element with the operation's <c>$ref</c>s replaced by the ItemIds they stand for; as sent when it has none.</summary>
    private static JsonElement? Substituted(BatchRun run, BatchOperation operation, JsonElement? element) =>
        element is { } value && run.References[operation.Index].Count > 0
            ? BatchReferences.Substitute(value, run.Resolve)
            : element;

    private static string ItemIdOf(BatchRun run, BatchOperation operation)
    {
        var itemId = Substituted(run, operation, operation.ItemId)!.Value.GetString()!;
        GatewayOperationSteps.CheckItemId(itemId);
        return itemId;
    }

    private async Task<BatchOperationResult> InsertAsync(BatchOperation operation, EntityModel model, string name, JsonElement input)
    {
        var record = GatewayOperationSteps.ReadRecord(input, model, WriteOperation.Insert);
        GatewayOperationSteps.CheckBodyItemId(record, index: null);

        var response = await engine.InsertAsync(model, new InsertCommand(name, GatewayOperationSteps.Lazy(record)));
        ThrowIfNotFound(response);
        return Ok(operation) with { ItemId = response.ItemId, TotalImpactedData = 1 };
    }

    private async Task<BatchOperationResult> InsertManyAsync(BatchOperation operation, EntityModel model, string name, JsonElement input)
    {
        var records = steps.ReadRecords(input, model);

        try
        {
            var response = await engine.InsertManyAsync(model, new InsertManyCommand(name, new Lazy<List<Dictionary<string, object?>>>(() => records)));
            return Ok(operation) with { ItemIds = response.ItemIds, TotalImpactedData = response.TotalImpactedData };
        }
        catch (GatewayException ex) when (ex is { ItemIndex: int, FieldErrors: not null })
        {
            throw AtItem(ex);
        }
    }

    /// <summary>
    /// An engine validation failure of one array row, with the row in the message and in each field's path, as the
    /// reader answers it (<c>JsonRecordReader.AtItem</c>; spec Example 2: <c>[1].Qty</c>).
    /// </summary>
    internal static GatewayException AtItem(GatewayException ex)
    {
        var index = ex.ItemIndex!.Value;
        var errors = ex.FieldErrors!
            .Select(e => new GatewayFieldError($"[{index}].{e.Field}", $"Item {index}: {e.Message}", e.ValidationType))
            .ToList();
        return new GatewayException(ex.Code, $"Item {index}: {ex.Message}", errors) { ItemIndex = index };
    }

    private async Task<BatchOperationResult> UpdateAsync(BatchOperation operation, EntityModel model, string name, JsonElement whereJson, JsonElement input)
    {
        var where = steps.ReadWhere(whereJson, model);
        var changes = GatewayOperationSteps.ReadRecord(input, model, WriteOperation.Update);
        steps.GuardColumns(model, where, null, PolicyOperation.EDIT);
        GatewayOperationSteps.RequireWhere(where, "update");

        var response = await engine.UpdateManyAsync(model, new UpdateManyCommand(name, where, GatewayOperationSteps.Lazy(changes), BoundByReadRules: true));
        ThrowIfNotFound(response);
        return Ok(operation) with { TotalImpactedData = response.TotalImpactedData };
    }

    private async Task<BatchOperationResult> UpsertAsync(BatchOperation operation, EntityModel model, string name, string itemId, JsonElement input)
    {
        var record = GatewayOperationSteps.ReadUpsertRecord(input, model, itemId);

        var result = await engine.UpsertAsync(model, new UpsertCommand(name, itemId, GatewayOperationSteps.Lazy(record)));
        ThrowIfNotFound(result.Response);
        return Ok(operation) with { ItemId = result.Response.ItemId ?? itemId, Created = result.Created, TotalImpactedData = 1 };
    }

    private async Task<BatchOperationResult> DeleteAsync(BatchOperation operation, EntityModel model, string name, JsonElement whereJson)
    {
        var where = steps.ReadWhere(whereJson, model);
        steps.GuardColumns(model, where, null, PolicyOperation.DELETE);
        GatewayOperationSteps.RequireWhere(where, "delete");

        var response = await engine.DeleteManyAsync(model, new DeleteManyCommand(name, where, operation.HardDelete, BoundByReadRules: true));
        ThrowIfNotFound(response);
        return Ok(operation) with { TotalImpactedData = response.TotalImpactedData };
    }

    /// <summary>A write that matched no record the caller may touch fails the operation: 404 <c>NOT_FOUND</c>, the engine's message.</summary>
    private static void ThrowIfNotFound(ActionResponse response)
    {
        if (response is NotFoundActionResponse)
            throw new GatewayException(GatewayProblemMapper.NotFoundCode,
                string.IsNullOrWhiteSpace(response.Message)
                    ? "No matching record was found, or you don't have permission to access it."
                    : response.Message);
    }

    private static BatchOperationResult Ok(BatchOperation operation) => new(operation.Index, operation.Id, BatchResultStatus.Ok);
}
