using System.Diagnostics;
using System.Text.Json;
using Blocks.Genesis;
using Blocks.Genesis.DataAccess.Evaluation;
using DataGateway.DomainService;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Validators;
using DataGateway.Rest.Entities;
using DataGateway.Rest.Logging;
using DataGateway.Rest.Parsing;
using Microsoft.Extensions.Logging;

namespace DataGateway.Rest.Import;

/// <summary>Runs one data import job (spec #385 §6.3); never throws for the job's own failures.</summary>
public interface IDataImportJob
{
    Task<DataImportOutcome> RunAsync(DataImportEvent importEvent, CancellationToken cancellationToken = default);
}

/// <summary>
/// The import of one JSON file into one schema, all or nothing (spec #385 §6.3), the first job-level failure ending it
/// with nothing written:
/// <list type="number">
/// <item>the file, read as the message's caller from the event's project, at most 10 MB (<c>FILE_NOT_FOUND</c>,
/// <c>FILE_TOO_LARGE</c>); it is never changed or deleted;</item>
/// <item>UTF-8 JSON (a BOM allowed): an array of 1 to 1000 items, or a schema data export holding as many
/// (<c>INVALID_FILE</c>) of this schema (<c>EXPORT_SCHEMA_MISMATCH</c>) in the known format version
/// (<c>EXPORT_VERSION_NOT_SUPPORTED</c>);</item>
/// <item>from here as the caller in the event's project with the console session's access: the principal is root, so
/// row and column rules do not apply (D4, D14), schema validation does;</item>
/// <item>the schema live now (<c>SCHEMA_NOT_LIVE</c>), transactions on the pinned data source (<c>ATOMIC_NOT_SUPPORTED</c>);</item>
/// <item>of an export file only: the records whose ItemId is already stored, soft-deleted ones included, are skipped and
/// counted, never changed;</item>
/// <item>the system fields a record gives (audit fields and access lists, <see cref="ImportSystemFields"/>), checked and
/// stored as sent; those it leaves out are stamped as on any insert;</item>
/// <item>every record read as REST <c>insertMany</c> reads it and checked with the engine's own checks, every error
/// collected (<c>VALIDATION_FAILED</c>);</item>
/// <item>one transaction around the engine's <c>InsertManyAsync</c>; its after-write work runs only after the commit.</item>
/// </list>
/// Logs carry ids, counts, the outcome code and the duration, never a value of the file.
/// </summary>
public sealed partial class DataImportJob(
    IEntityModelProvider models,
    IGatewayDataEngine engine,
    IGatewayImportChecks checks,
    IGatewayTransactions transactions,
    IDataImportFileReader files,
    ILogger<DataImportJob> logger) : IDataImportJob
{
    /// <summary>The most records one file may hold (the REST API's bulk limit, 362-D10).</summary>
    public const int MaxRecords = 1000;

    private readonly ILogger<DataImportJob> _logger = logger;

    public async Task<DataImportOutcome> RunAsync(DataImportEvent importEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(importEvent);
        var watch = Stopwatch.StartNew();
        LogStarted(_logger, importEvent.FileId, importEvent.SchemaName, importEvent.ProjectKey);
        var records = 0;
        DataImportOutcome outcome;
        try
        {
            (outcome, records) = await ImportAsync(importEvent, cancellationToken);
        }
        catch (Exception ex)
        {
            // The type only in the message line: a store message could carry a value of the file.
            LogUnexpected(_logger, ex.GetType().Name, importEvent.FileId, importEvent.SchemaName, importEvent.ProjectKey);
            outcome = DataImportOutcome.Failed(DataImportCodes.ImportFailed);
        }

        LogFinished(importEvent.FileId, importEvent.SchemaName, importEvent.ProjectKey, records, outcome.Errors.Count,
            outcome.ErrorCode ?? "OK", watch.ElapsedMilliseconds);
        return outcome;
    }

    private async Task<(DataImportOutcome Outcome, int Records)> ImportAsync(DataImportEvent importEvent, CancellationToken cancellationToken)
    {
        // Storage reads in the project of the message's security context: it must be the event's project.
        if (!string.Equals(BlocksContext.GetContext()?.TenantId, importEvent.ProjectKey, StringComparison.Ordinal))
        {
            LogWrongProject(_logger, importEvent.FileId, importEvent.ProjectKey);
            return (DataImportOutcome.Failed(DataImportCodes.ImportFailed), 0);
        }

        byte[] bytes;
        try
        {
            bytes = await files.ReadAsync(importEvent.FileId, cancellationToken);
        }
        catch (SchemaImportFileException ex)
        {
            return (Failed(ex.Code), 0);
        }

        var (parsed, parseError) = DataImportFile.Parse(bytes, importEvent.SchemaName);
        if (parsed is null)
            return (Failed(parseError ?? DataImportCodes.InvalidFile), 0);

        using var file = parsed;
        var outcome = await RunAsCallerAsync(importEvent, () => ImportRecordsAsync(importEvent, file, cancellationToken));
        return (outcome, file.Items.Count);
    }

    private async Task<DataImportOutcome> ImportRecordsAsync(DataImportEvent importEvent, DataImportFile file, CancellationToken cancellationToken)
    {
        // Schema drift is judged now (Rule 15): the version live when the job runs.
        var entity = SchemaNameRules.IsValid(importEvent.SchemaName) ? await models.GetAsync(importEvent.ProjectKey, importEvent.SchemaName) : null;
        if (entity is null)
            return Failed(DataImportCodes.SchemaNotLive);

        var operationName = RestRouteNames.OperationName(RestOperation.InsertMany, entity.Schema.SchemaName);
        var log = BeginRequestLog(importEvent, entity, operationName);
        var outcome = await transactions.RunPinnedAsync(() => ImportFileAsync(entity, file, operationName, cancellationToken));
        EndRequestLog(log, outcome);
        return outcome;
    }

    private async Task<DataImportOutcome> ImportFileAsync(EntityModel entity, DataImportFile file, string operationName, CancellationToken cancellationToken)
    {
        if (await transactions.CheckAtomicSupportAsync(cancellationToken) == AtomicBatchSupport.NotAvailable)
            return Failed(DataImportCodes.AtomicNotSupported);
        return file.IsExport
            ? await ImportExportAsync(entity, file, operationName, cancellationToken)
            : await ValidateAndWriteAsync(entity, file.Items, operationName, cancellationToken);
    }

    /// <summary>
    /// The records of an export file that are not stored yet. The errors keep the records' numbers in the file.
    /// </summary>
    private async Task<DataImportOutcome> ImportExportAsync(EntityModel entity, DataImportFile file, string operationName, CancellationToken cancellationToken)
    {
        var ids = file.Items.Select(DataImportFile.ItemIdOf).ToList();
        var stored = await checks.FindStoredItemIdsAsync(entity, ids.OfType<string>().Distinct(StringComparer.Ordinal).ToList());
        var positions = Enumerable.Range(0, file.Items.Count).Where(index => ids[index] is not { } id || !stored.Contains(id)).ToList();
        var skipped = file.Items.Count - positions.Count;
        if (positions.Count == 0)
            return DataImportOutcome.Success(0, skipped);

        var items = positions.Select(position => file.Items[position]).ToList();
        var outcome = await ValidateAndWriteAsync(entity, items, operationName, cancellationToken);
        return outcome.IsSuccess
            ? outcome with { SkippedCount = skipped }
            : outcome with { Errors = outcome.Errors.Select(error => ForExport(error, positions, file.PiiFieldsOmitted)).ToList() };
    }

    /// <summary>An error with its record's number in the file, and why the field is missing when the export left it out.</summary>
    private static DataImportError ForExport(DataImportError error, IReadOnlyList<int> positions, IReadOnlySet<string> piiFieldsOmitted)
    {
        if (error.Record is { } record && record >= 1 && record <= positions.Count)
            error = error with { Record = positions[record - 1] + 1 };
        return error is { ValidationType: RequiredType, Field: { } field } && piiFieldsOmitted.Contains(ListIndex().Replace(field, string.Empty))
            ? error with { Message = $"{error.Message} {DataImportCodes.OmittedPiiHint}" }
            : error;
    }

    private const string RequiredType = "Required";

    [System.Text.RegularExpressions.GeneratedRegex(@"\[\d+\]", System.Text.RegularExpressions.RegexOptions.CultureInvariant, 1000)]
    private static partial System.Text.RegularExpressions.Regex ListIndex();

    private async Task<DataImportOutcome> ValidateAndWriteAsync(EntityModel entity, IReadOnlyList<JsonElement> items, string operationName, CancellationToken cancellationToken)
    {
        // Read and check on copies the checks may change (defaults); the write reads the file again.
        var systemFields = ImportSystemFields.Of(entity);
        var split = items.Select(item => ImportSystemFields.Split(item, systemFields)).ToList();
        var bodies = split.Select(item => item.Body).ToList();
        var (records, readErrors) = ReadRecords(bodies, entity);
        var found = new List<GatewayRecordError>(readErrors);
        found.AddRange(split.SelectMany((item, index) => item.Errors.Select(e => new GatewayRecordError(index, e.Field, e.Message, e.ValidationType))));
        found.AddRange(await checks.ValidateInsertsAsync(entity, records));
        if (found.Count > 0)
            return DataImportOutcome.Invalid(ToErrors(found, items));

        var systemValues = split.Select(item => item.Values).ToList();
        try
        {
            var inserted = await transactions.RunAtomicAsync(async _ =>
            {
                // Each attempt reads the records again: an aborted attempt may have changed the ones it wrote.
                var fresh = ReadRecords(bodies, entity).Records.Select(r => r!).ToList();
                var response = await engine.InsertManyAsync(entity,
                    new InsertManyCommand(operationName, new Lazy<List<Dictionary<string, object?>>>(() => fresh), systemValues));
                return response.TotalImpactedData;
            }, cancellationToken);
            return DataImportOutcome.Success((int)inserted);
        }
        catch (GatewayTransactionException ex)
        {
            return TransactionFailed(ex);
        }
        catch (GatewayException ex) when (ex.FieldErrors is { Count: > 0 })
        {
            // Another write took a unique value or an ItemId after the checks (D22): name the records where possible.
            var again = await checks.CheckUniquenessAsync(entity, ReadRecords(bodies, entity).Records);
            var errors = again.Count > 0
                ? ToErrors(again, items)
                : ex.FieldErrors.Select(e => Clean(new DataImportError(RecordOf(ex.ItemIndex, e.Message), e.Field, e.Message, e.ValidationType), items)).ToList();
            LogRace(_logger, errors.Count);
            return DataImportOutcome.Invalid(errors);
        }
    }

    /// <summary>The 1-based record of an engine error: its item index, else the "Item n: " (0-based) its message starts with.</summary>
    internal static int? RecordOf(int? itemIndex, string message)
    {
        if (itemIndex is { } index)
            return index + 1;
        var match = ItemNumber().Match(message);
        return match.Success && int.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var item)
            ? item + 1
            : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^Item (\d{1,4}): ", System.Text.RegularExpressions.RegexOptions.CultureInvariant, 1000)]
    private static partial System.Text.RegularExpressions.Regex ItemNumber();

    private DataImportOutcome TransactionFailed(GatewayTransactionException ex)
    {
        var code = ex.Kind switch
        {
            GatewayTransactionFailure.NotSupported => DataImportCodes.AtomicNotSupported,
            GatewayTransactionFailure.Conflict => DataImportCodes.TransactionConflict,
            GatewayTransactionFailure.Timeout => DataImportCodes.TransactionTimeout,
            GatewayTransactionFailure.TooLarge => DataImportCodes.TransactionTooLarge,
            _ => DataImportCodes.TransactionOutcomeUnknown,
        };
        if (code == DataImportCodes.TransactionOutcomeUnknown)
            LogOutcomeUnknown(_logger, ex.GetType().Name);
        return Failed(code);
    }

    /// <summary>
    /// Each item read as REST <c>insertMany</c> reads a record (<see cref="JsonRecordReader"/> with the item-id rule),
    /// but on its own: an item that cannot be read is null in <c>Records</c>, with its error (the reader stops at the
    /// first bad field of a record).
    /// </summary>
    internal static (List<Dictionary<string, object?>?> Records, List<GatewayRecordError> Errors) ReadRecords(IReadOnlyList<JsonElement> items, EntityModel entity)
    {
        var records = new List<Dictionary<string, object?>?>(items.Count);
        var errors = new List<GatewayRecordError>();
        for (var index = 0; index < items.Count; index++)
        {
            if (items[index].ValueKind != JsonValueKind.Object)
            {
                records.Add(null);
                errors.Add(new GatewayRecordError(index, null, DataImportCodes.NotAnObjectMessage, FieldPaths.InvalidValueType));
                continue;
            }
            try
            {
                var record = GatewayOperationSteps.ReadRecord(items[index], entity, WriteOperation.Insert);
                GatewayOperationSteps.CheckBodyItemId(record, index: null);
                records.Add(record);
            }
            catch (RestRequestException ex)
            {
                records.Add(null);
                if (ex.Errors is { Count: > 0 } fieldErrors)
                    errors.AddRange(fieldErrors.Select(e => new GatewayRecordError(index, e.Field, e.Message, e.ValidationType)));
                else
                    errors.Add(new GatewayRecordError(index, null, ex.Message, FieldPaths.InvalidValueType));
            }
        }
        return (records, errors);
    }

    /// <summary>The errors with 1-based record numbers, in record order (stable, so field order is kept), values hidden.</summary>
    private static List<DataImportError> ToErrors(IEnumerable<GatewayRecordError> errors, IReadOnlyList<JsonElement> items) =>
        errors
            .Select(e => Clean(new DataImportError(e.Index + 1, e.Field, e.Message, e.ValidationType), items))
            .OrderBy(e => e.Record ?? int.MaxValue)
            .ToList();

    /// <summary>T5: a message that would show a value of its record (any record, when it has none) says only that the value is not valid.</summary>
    private static DataImportError Clean(DataImportError error, IReadOnlyList<JsonElement> items)
    {
        error = error with { Message = ItemPrefix().Replace(error.Message, string.Empty), Field = StripIndexPath(error.Field) };
        var sources = error.Record is { } record && record >= 1 && record <= items.Count ? [items[record - 1]] : items;
        return ImportValueGuard.ShowsAnyValue(error.Message, sources)
            ? error with { Message = DataImportCodes.ValueHiddenMessage }
            : error;
    }

    /// <summary>Rule 16: a record-relative field (a <c>[i].</c> batch path prefix dropped).</summary>
    private static string? StripIndexPath(string? field) =>
        field is null ? null : IndexPath().Replace(field, string.Empty);

    [System.Text.RegularExpressions.GeneratedRegex(@"^(Item \d+: )+", System.Text.RegularExpressions.RegexOptions.CultureInvariant, 1000)]
    private static partial System.Text.RegularExpressions.Regex ItemPrefix();

    [System.Text.RegularExpressions.GeneratedRegex(@"^\[\d+\]\.", System.Text.RegularExpressions.RegexOptions.CultureInvariant, 1000)]
    private static partial System.Text.RegularExpressions.Regex IndexPath();

    private static DataImportOutcome Failed(string code) => DataImportOutcome.Failed(code);

    /// <summary>
    /// Runs <paramref name="work"/> as the import's caller: the event's project and user, with the console session's
    /// access (impersonated, so the gateway's principal is root and row and column rules are skipped).
    /// </summary>
    private static async Task<T> RunAsCallerAsync<T>(DataImportEvent importEvent, Func<Task<T>> work)
    {
        var previous = BlocksContext.GetContext();
        var previousRequest = RequestContextAccessor.Current;
        BlocksContext.SetContext(CallerContext(importEvent), false);
        RequestContextAccessor.Current = new RequestContext { TenantId = importEvent.ProjectKey, BlocksKey = importEvent.ProjectKey };
        try
        {
            return await work();
        }
        finally
        {
            RequestContextAccessor.Current = previousRequest;
            BlocksContext.SetContext(previous, previous is not null);
        }
    }

    internal static BlocksContext CallerContext(DataImportEvent importEvent) => BlocksContext.Create(
        tenantId: importEvent.ProjectKey,
        roles: [],
        userId: importEvent.CallerUserId ?? string.Empty,
        isAuthenticated: true,
        requestUri: string.Empty,
        organizationId: importEvent.CallerOrganizationId ?? string.Empty,
        expireOn: DateTime.UtcNow.AddHours(1),
        email: string.Empty,
        permissions: [],
        userName: string.Empty,
        phoneNumber: string.Empty,
        displayName: string.Empty,
        oauthToken: string.Empty,
        originalTenantId: string.IsNullOrEmpty(importEvent.CallerTenantId) ? importEvent.ProjectKey : importEvent.CallerTenantId,
        applicationDomain: string.Empty,
        impersonated: true,
        impersonationSessionId: string.Empty);

    // ---- the request log (Rule 23, T6): the gateway operation on the job's activity, as REST insertMany ----

    private static GatewayOperation BeginRequestLog(DataImportEvent importEvent, EntityModel entity, string operationName)
    {
        var operation = GatewayOperationActivity.GetOrCreate(Activity.Current);
        operation.Transport = RestOperationLog.Transport;
        operation.OperationType = "mutation";
        operation.SchemaName = operationName;
        operation.EntityName = entity.Schema.SchemaName;
        operation.OperationQuery = $"IMPORT {entity.Schema.SchemaName} fileId={LogMasking.OneLine(importEvent.FileId)}";
        // An import comes from the console's impersonated session: not an in-app request.
        operation.InAppRequest = false;
        return operation;
    }

    private static void EndRequestLog(GatewayOperation operation, DataImportOutcome outcome)
    {
        var activity = Activity.Current;
        if (!outcome.IsSuccess && outcome.ErrorCode is { } code)
        {
            var kind = code == DataImportCodes.ValidationFailed ? GatewayFailureKind.Validation : GatewayFailureKind.Unhandled;
            GatewayOperationActivity.MarkFailed(activity, kind, DataImportCodes.MessageFor(code), code);
        }
        GatewayOperationActivity.Tag(activity, operation);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Data import started: fileId={FileId}, schemaName={SchemaName}, projectKey={ProjectKey}")]
    private static partial void LogStarted(ILogger logger, string fileId, string schemaName, string projectKey);

    [LoggerMessage(Level = LogLevel.Information, Message = "Data import finished: fileId={FileId}, schemaName={SchemaName}, projectKey={ProjectKey}, records={RecordCount}, errors={ErrorCount}, outcome={Outcome}, durationMs={DurationMs}")]
    private partial void LogFinished(string fileId, string schemaName, string projectKey, int recordCount, int errorCount, string outcome, long durationMs);

    [LoggerMessage(Level = LogLevel.Error, Message = "Data import failed unexpectedly ({Failure}): fileId={FileId}, schemaName={SchemaName}, projectKey={ProjectKey}")]
    private static partial void LogUnexpected(ILogger logger, string failure, string fileId, string schemaName, string projectKey);

    [LoggerMessage(Level = LogLevel.Error, Message = "Data import refused: the message's project is not the event's project (fileId={FileId}, projectKey={ProjectKey})")]
    private static partial void LogWrongProject(ILogger logger, string fileId, string projectKey);

    [LoggerMessage(Level = LogLevel.Error, Message = "Data import commit outcome is unknown ({Failure}); no change events were sent")]
    private static partial void LogOutcomeUnknown(ILogger logger, string failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Data import lost a race at commit: {ErrorCount} duplicate errors")]
    private static partial void LogRace(ILogger logger, int errorCount);
}
