using DataGateway.DomainService.Gateway;
using DataGateway.Rest.Errors;
using Microsoft.AspNetCore.Http;

namespace DataGateway.Rest.Batch;

/// <summary>
/// A batch refused as a whole before any operation ran (spec §6.3 steps 2 to 5): answered in the batch body with
/// <paramref name="status"/>, <paramref name="code"/> and <paramref name="message"/>, the one field error, and the
/// operation concerned, when one is; never with results.
/// </summary>
internal sealed class BatchRefusalException(
    int status,
    string code,
    string message,
    GatewayFieldError? fieldError = null,
    int? operationIndex = null,
    string? operationId = null) : Exception(message)
{
    public int Status { get; } = status;

    public string Code { get; } = code;

    public GatewayFieldError? FieldError { get; } = fieldError;

    public int? OperationIndex { get; } = operationIndex;

    public string? OperationId { get; } = operationId;

    /// <summary>A 400 <c>INVALID_BATCH</c> at <paramref name="path"/> (a JSON path such as <c>operations[2].where</c>).</summary>
    public static BatchRefusalException InvalidBatch(string path, string message, int? index = null, string? id = null) =>
        new(StatusCodes.Status400BadRequest, GatewayProblemMapper.InvalidBatchCode, message,
            new GatewayFieldError(path, message, GatewayProblemMapper.InvalidValueType), index, id);

    /// <summary>A 400 <c>INVALID_REF</c> for the <c>$ref</c> at <paramref name="path"/> of operation <paramref name="index"/>.</summary>
    public static BatchRefusalException InvalidRef(string path, string message, int index, string? id) =>
        new(StatusCodes.Status400BadRequest, GatewayProblemMapper.InvalidRefCode, message,
            new GatewayFieldError(path, message, GatewayProblemMapper.InvalidValueType), index, id);
}
