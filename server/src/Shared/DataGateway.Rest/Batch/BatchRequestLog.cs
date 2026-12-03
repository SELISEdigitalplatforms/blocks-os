using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.Genesis.DataAccess.Evaluation;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.Rest.Logging;
using Microsoft.AspNetCore.Http;

namespace DataGateway.Rest.Batch;

/// <summary>
/// The one request-log entry of a batch (data gateway batch spec §6.7): the <see cref="GatewayOperation"/> tag with
/// transport <c>rest</c>, name <c>batch</c>, type <c>mutation</c>, no entity, collection or store query (the engine
/// fills those per operation; they are reset here), the rows the saved operations wrote, the request line and body
/// with personal data masked per operation's schema, and <see cref="GatewayOperation.Batch"/>: mode, outcome,
/// attempts and one line per operation, without data values.
/// </summary>
internal sealed class BatchRequestLog
{
    private const string UnreadableBody = "<unreadable body>";
    private const string ItemIdFieldName = "ItemId";
    private static readonly string[] MaskedMembers = ["where", "input", "itemId"];

    private readonly HttpContext _http;
    private readonly JsonElement _body;
    private readonly GatewayOperation _operation;
    private readonly Dictionary<string, EntityModel> _entities = new(StringComparer.Ordinal);
    private BatchRequest? _request;
    private bool _schemasChecked;
    private string _outcome = GatewayBatchOutcome.Refused;
    private int _attempts;
    private IReadOnlyList<BatchOperationResult>? _results;
    private bool _rowsSaved;
    private (string Kind, string Code, string Message)? _failure;

    private BatchRequestLog(HttpContext http, JsonElement body, GatewayOperation operation)
    {
        _http = http;
        _body = body;
        _operation = operation;
    }

    public static BatchRequestLog Begin(HttpContext http, JsonElement body)
    {
        var operation = GatewayOperationActivity.GetOrCreate(Activity.Current);
        operation.Transport = RestOperationLog.Transport;
        operation.OperationType = "mutation";
        operation.SchemaName = RestRouteNames.Batch;
        return new BatchRequestLog(http, body, operation);
    }

    /// <summary>The batch as read: its mode and one line per operation.</summary>
    public void UseRequest(BatchRequest request) => _request = request;

    /// <summary>The schemas are being loaded: from now on the body is masked per operation's schema, not as a whole.</summary>
    public void SchemasChecked() => _schemasChecked = true;

    /// <summary>A loaded schema: its personal-data fields are masked in the operations on it.</summary>
    public void UseEntity(string schemaName, EntityModel entity) => _entities[schemaName] = entity;

    /// <summary>
    /// How the batch ended. <paramref name="rowsSaved"/>: whether the <c>OK</c> results' rows were really saved
    /// (false when rolled back or the outcome is unknown), which is what the lines and the document count show.
    /// </summary>
    public void Ended(string outcome, int attempts, IReadOnlyList<BatchOperationResult>? results, bool rowsSaved)
    {
        _outcome = outcome;
        _attempts = attempts;
        _results = results;
        _rowsSaved = rowsSaved;
    }

    /// <summary>Why the batch did not answer 200; the log keeps the internal message, which the answer never carries.</summary>
    public void Failed(string kind, string code, string message) => _failure = (kind, code, message);

    /// <summary>Writes the entry onto the request's activity.</summary>
    public void Finish()
    {
        var operation = _operation;
        operation.Transport = RestOperationLog.Transport;
        operation.OperationType = "mutation";
        operation.SchemaName = RestRouteNames.Batch;
        operation.EntityName = string.Empty;
        operation.CollectionName = string.Empty;
        operation.MongoQuery = string.Empty;
        operation.DocumentCount = _rowsSaved ? (int)Math.Min(int.MaxValue, OkResults().Sum(r => r.TotalImpactedData ?? 0)) : 0;
        operation.OperationQuery = RestOperationLog.Truncate(Describe());
        operation.InAppRequest = RestOperationLog.IsInAppRequest();
        // The engine may have marked an operation of an earlier attempt failed; the batch's own answer decides.
        operation.ResponseStatus = _failure is null ? "success" : "failed";
        operation.FailureKind = _failure?.Kind ?? string.Empty;
        operation.FailureCode = _failure?.Code ?? string.Empty;
        operation.FailureMessage = _failure?.Message ?? string.Empty;
        operation.Batch = new GatewayBatchLog
        {
            Atomic = _request?.Atomic ?? BatchRequestReader.RequestedAtomic(_body),
            Outcome = _outcome,
            Attempts = _attempts,
            Operations = Lines(),
        };
        GatewayOperationActivity.Tag(Activity.Current, operation);
    }

    private IEnumerable<BatchOperationResult> OkResults() =>
        (_results ?? []).Where(result => result.Status == BatchResultStatus.Ok);

    private List<GatewayBatchLogLine> Lines()
    {
        if (_request is null)
            return [];
        return _request.Operations.Select(operation =>
        {
            var result = _results is { } results && operation.Index < results.Count ? results[operation.Index] : null;
            var status = result?.Status ?? BatchResultStatus.NotRun;
            return new GatewayBatchLogLine
            {
                Index = operation.Index,
                Id = operation.Id,
                Schema = operation.Schema,
                Op = operation.Op,
                Status = status,
                RowsAffected = _rowsSaved && status == BatchResultStatus.Ok ? result!.TotalImpactedData ?? 0 : 0,
            };
        }).ToList();
    }

    private string Describe()
    {
        var text = RestOperationLog.RequestLine(_http);
        if (_body.ValueKind != JsonValueKind.Undefined)
            text.Append('\n').Append(MaskedBody());
        return text.ToString();
    }

    /// <summary>
    /// The body with personal data masked: every value, until the schemas are being loaded; then, per operation, the
    /// values under its schema's personal-data fields in its <c>where</c>, <c>input</c> and <c>itemId</c>, or every
    /// value there when its schema is unknown.
    /// </summary>
    private string MaskedBody()
    {
        try
        {
            var node = JsonNode.Parse(_body.GetRawText());
            if (!_schemasChecked)
            {
                if (node is JsonValue root)
                    return RestOperationLog.Masked(root).ToJsonString();
                RestOperationLog.Mask(node, maskAll: true, []);
            }
            else if (node is JsonObject { } batch && batch["operations"] is JsonArray operations)
            {
                foreach (var operation in operations.OfType<JsonObject>())
                    MaskOperation(operation);
            }
            return node?.ToJsonString() ?? "null";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            return UnreadableBody;
        }
    }

    private void MaskOperation(JsonObject operation)
    {
        var schema = operation["schema"] is JsonValue name && name.TryGetValue<string>(out var text) ? text : null;
        var piiNames = schema is not null && _entities.TryGetValue(schema, out var entity) ? RestOperationLog.PiiFieldNames(entity) : null;
        foreach (var member in MaskedMembers)
        {
            switch (operation[member])
            {
                case JsonValue value when piiNames is null || (member == "itemId" && piiNames.Contains(ItemIdFieldName)):
                    operation[member] = RestOperationLog.Masked(value);
                    break;
                case JsonValue:
                    break;
                case { } child:
                    RestOperationLog.Mask(child, maskAll: piiNames is null, piiNames ?? []);
                    break;
            }
        }
    }
}
