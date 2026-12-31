using System.Text.Json;
using Blocks.Genesis;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Validators;
using DataGateway.Rest.Entities;
using DataGateway.Rest.Errors;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DataGateway.Rest.Import;

/// <summary>Checks a data import request and queues its job (<c>POST schema-exchange/import-data</c>).</summary>
public interface IDataImportRequestService
{
    /// <summary>Checks the request (its JSON body is read only after the caller check) and queues the import.</summary>
    Task<ServiceResponse<ActionResponse>> QueueAsync(HttpContext http, CancellationToken cancellationToken);
}

/// <summary>
/// The import-data endpoint's checks (spec #385 §6.1), the first failure answering and nothing queued on any failure:
/// <list type="number">
/// <item>the caller: the <c>x-blocks-key</c> header and a valid token (401 <c>AUTH_NOT_AUTHENTICATED</c>), within
/// the gateway's rate limit (429 <c>RATE_LIMITED</c>), and the token must be the console's impersonated project
/// session, because the job writes as root (403 <c>IMPORT_NOT_ALLOWED</c>, D25);</item>
/// <item>the body (400 <c>INVALID_REQUEST</c>, one error per field);</item>
/// <item>the schema in the project's live version (404 <c>SCHEMA_NOT_LIVE</c>) and its write access level (401);</item>
/// <item>the file, from its Storage record only, as the caller (404 <c>FILE_NOT_FOUND</c>, 413 <c>FILE_TOO_LARGE</c>);</item>
/// <item>transactions on the project's data source, as <c>:batch</c> checks them (501 <c>ATOMIC_NOT_SUPPORTED</c>);</item>
/// <item>the <see cref="DataImportEvent"/> queued (200, or 500 <c>IMPORT_NOT_QUEUED</c>, the exception logged only).</item>
/// </list>
/// The endpoint carries no <c>ProtectedEndPoint</c> (Rule 10), so the caller is authenticated here, as the gateway does.
/// </summary>
public sealed class DataImportRequestService(
    IEntityModelProvider models,
    IDataImportFileReader files,
    IGatewayTransactions transactions,
    IMessageClient messages,
    ILogger<DataImportRequestService> logger) : IDataImportRequestService
{
    /// <summary>The longest file id and correlation id accepted.</summary>
    public const int MaxIdLength = 128;

    /// <summary>The largest request body read; a larger one is answered as an invalid body.</summary>
    public const int MaxBodyBytes = 65_536;

    public Task<ServiceResponse<ActionResponse>> QueueAsync(HttpContext http, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        return RunAsync(http, () => ReadBodyAsync(http.Request, cancellationToken), cancellationToken);
    }

    /// <summary>As <see cref="QueueAsync(HttpContext, CancellationToken)"/>, with the body already read (tests).</summary>
    internal Task<ServiceResponse<ActionResponse>> QueueAsync(HttpContext http, ImportDataRequest? request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        return RunAsync(http, () => Task.FromResult(request), cancellationToken);
    }

    private async Task<ServiceResponse<ActionResponse>> RunAsync(HttpContext http, Func<Task<ImportDataRequest?>> readBody, CancellationToken cancellationToken)
    {
        ImportDataRequest? request = null;
        try
        {
            return await CheckAndQueueAsync(http, async () => request = await readBody(), cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Data import was not queued: schemaName={SchemaName}, fileId={FileId}",
                LogMasking.OneLine(request?.SchemaName ?? string.Empty), LogMasking.OneLine(request?.FileId ?? string.Empty));
            return Error(StatusCodes.Status500InternalServerError, DataImportCodes.ImportNotQueued);
        }
    }

    private async Task<ServiceResponse<ActionResponse>> CheckAndQueueAsync(HttpContext http, Func<Task<ImportDataRequest?>> readBody, CancellationToken cancellationToken)
    {
        // 1. The caller.
        GatewayCaller caller;
        try
        {
            caller = await GatewayOperationSteps.AuthenticateAsync(http);
        }
        catch (GatewayException ex) when (ex.Code == GatewayProblemMapper.RateLimitedCode)
        {
            return Error(StatusCodes.Status429TooManyRequests, DataImportCodes.RateLimited);
        }
        catch (GatewayException)
        {
            return Error(StatusCodes.Status401Unauthorized, DataImportCodes.NotAuthenticated);
        }
        if (!caller.IsAuthenticated)
            return Error(StatusCodes.Status401Unauthorized, DataImportCodes.NotAuthenticated);
        var context = BlocksContext.GetContext();
        if (context?.Impersonated != true)
            return Error(StatusCodes.Status403Forbidden, DataImportCodes.ImportNotAllowed);

        // 2. The body, read only now so that a malformed one never answers before the caller check.
        var request = await readBody();
        var failures = Validate(request);
        if (failures.Count > 0)
            return Error(StatusCodes.Status400BadRequest, DataImportCodes.InvalidRequest, failures);
        var schemaName = request!.SchemaName!;
        var fileId = request.FileId!;

        // 3. The schema, live now, and its write access level (as insertMany checks it).
        var entity = await models.GetAsync(caller.TenantId, schemaName);
        if (entity is null)
            return Error(StatusCodes.Status404NotFound, DataImportCodes.SchemaNotLive);
        switch (SchemaAccessGate.Check(http, entity.Schema.WriteAccessLevel, SchemaAccessIntent.Write))
        {
            case SchemaAccessDecision.Allowed:
                break;
            case SchemaAccessDecision.FeatureDenied:
                // An environment member without "change records" (Enforce mode): the existing import refusal.
                return Error(StatusCodes.Status403Forbidden, DataImportCodes.ImportNotAllowed);
            default:
                return Error(StatusCodes.Status401Unauthorized, DataImportCodes.NotAuthenticated);
        }

        // 4. The file: its record only, never its content (P-a: the answer does not grow with the file).
        try
        {
            await files.CheckAsync(fileId);
        }
        catch (SchemaImportFileException ex)
        {
            return Error(ex.StatusCode, ex.Code);
        }

        // 5. Transactions on the project's data source, before anything is queued.
        var support = await transactions.RunPinnedAsync(() => transactions.CheckAtomicSupportAsync(cancellationToken));
        if (support == AtomicBatchSupport.NotAvailable)
        {
            return new ServiceResponse<ActionResponse>()
                .SetSuccess(new ActionResponse { Acknowledged = false, Message = DataImportCodes.AtomicNotSupportedMessage },
                    StatusCodes.Status501NotImplemented)
                .SetErrorMessage(DataImportCodes.AtomicNotSupported);
        }

        // 6. The job: every value from the check and the token, none from another request field.
        await messages.SendToConsumerAsync(new ConsumerMessage<DataImportEvent>
        {
            ConsumerName = GraphQlConstant.DataGatewayQueueName,
            Payload = new DataImportEvent
            {
                FileId = fileId,
                ProjectKey = caller.TenantId,
                SchemaName = entity.Schema.SchemaName,
                MessageCoRelationId = request.MessageCoRelationId,
                CallerUserId = context.UserId ?? string.Empty,
                CallerTenantId = context.OriginalTenantId ?? string.Empty,
                CallerOrganizationId = context.OrganizationId ?? string.Empty,
                CreatedAt = DateTime.UtcNow,
            },
        });

        logger.LogInformation("Data import queued: fileId={FileId}, projectKey={ProjectKey}, schemaName={SchemaName}",
            LogMasking.OneLine(fileId), LogMasking.OneLine(caller.TenantId), entity.Schema.SchemaName);
        return new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true, ItemId = fileId, TotalImpactedData = 0 });
    }

    /// <summary>
    /// The body as a JSON object of strings. A field that is not a string reads as missing and a body that is not a JSON
    /// object (or larger than <see cref="MaxBodyBytes"/>) as no body, so each is answered by <see cref="Validate"/> with
    /// 400 <c>INVALID_REQUEST</c> instead of the framework's own 400.
    /// </summary>
    internal static async Task<ImportDataRequest?> ReadBodyAsync(HttpRequest httpRequest, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await httpRequest.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
                return null;
            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }
        if (buffer.Length == 0)
            return null;

        try
        {
            using var document = JsonDocument.Parse(buffer.ToArray());
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            return new ImportDataRequest
            {
                SchemaName = Text(document.RootElement, nameof(ImportDataRequest.SchemaName)),
                FileId = Text(document.RootElement, nameof(ImportDataRequest.FileId)),
                MessageCoRelationId = Text(document.RootElement, nameof(ImportDataRequest.MessageCoRelationId)),
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A property's string value, its name matched ignoring case (as MVC binds); null when absent or not a string.</summary>
    private static string? Text(JsonElement body, string name)
    {
        var value = body.EnumerateObject()
            .Where(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            .Select(property => (JsonElement?)property.Value)
            .FirstOrDefault();
        return value is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;
    }

    /// <summary>One failure per field that breaks §6.1's rules, in body order.</summary>
    internal static List<ValidationFailure> Validate(ImportDataRequest? request)
    {
        var failures = new List<ValidationFailure>();
        if (string.IsNullOrWhiteSpace(request?.SchemaName))
            failures.Add(new ValidationFailure(nameof(ImportDataRequest.SchemaName), "SchemaName is required."));
        else if (!SchemaNameRules.IsValid(request.SchemaName))
            failures.Add(new ValidationFailure(nameof(ImportDataRequest.SchemaName), "SchemaName is not a valid schema name."));

        if (string.IsNullOrWhiteSpace(request?.FileId))
            failures.Add(new ValidationFailure(nameof(ImportDataRequest.FileId), "FileId is required."));
        else if (request.FileId.Length > MaxIdLength)
            failures.Add(new ValidationFailure(nameof(ImportDataRequest.FileId), $"FileId must be at most {MaxIdLength} characters."));

        if (string.IsNullOrWhiteSpace(request?.MessageCoRelationId))
            failures.Add(new ValidationFailure(nameof(ImportDataRequest.MessageCoRelationId), "MessageCoRelationId is required."));
        else if (request.MessageCoRelationId.Length > MaxIdLength)
            failures.Add(new ValidationFailure(nameof(ImportDataRequest.MessageCoRelationId), $"MessageCoRelationId must be at most {MaxIdLength} characters."));
        return failures;
    }

    private static ServiceResponse<ActionResponse> Error(int status, string code, IList<ValidationFailure>? failures = null) =>
        new ServiceResponse<ActionResponse>().SetErrors(failures ?? [], status).SetErrorMessage(code);
}
