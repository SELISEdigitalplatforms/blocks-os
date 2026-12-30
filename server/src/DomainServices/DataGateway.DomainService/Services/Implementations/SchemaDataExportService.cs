using System.Globalization;
using System.Text.Json;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Schemas;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;

namespace DataGateway.DomainService.Services;

/// <summary>
/// The schema data export (spec #345), shaped as the schema export (request, event, gated consumer, storage,
/// notification), with a cursor read and the file written to temp files instead of memory. Fields and PII flags come
/// from the project's live published version, never from the drafts.
/// </summary>
public sealed partial class SchemaDataExportService : ISchemaDataExportService
{
    public const string SchemaNameRequired = "SCHEMA_NAME_REQUIRED";
    public const string SchemaNotFound = "SCHEMA_NOT_FOUND";
    public const string Format = "blocks.data.schema-data-export";
    public const int FormatVersion = 1;

    /// <summary>Documents per read batch (as <c>RestLimits.MaxPageSize</c>'s default; that one is an Api setting).</summary>
    public const int BatchSize = 1000;

    private const string ExportedAtFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    private readonly IMessageClient _messageClient;
    private readonly IGqlDbRepository _records;
    private readonly IDbRepository _dbRepository;
    private readonly ISchemaVersionStore _versions;
    private readonly IEntityViewStore _views;
    private readonly ISchemaSnapshotStore _snapshots;
    private readonly ILogger<SchemaDataExportService> _logger;

    public SchemaDataExportService(
        IMessageClient messageClient,
        IGqlDbRepository records,
        IDbRepository dbRepository,
        ISchemaVersionStore versions,
        IEntityViewStore views,
        ISchemaSnapshotStore snapshots,
        ILogger<SchemaDataExportService> logger)
    {
        _messageClient = messageClient;
        _records = records;
        _dbRepository = dbRepository;
        _versions = versions;
        _views = views;
        _snapshots = snapshots;
        _logger = logger;
    }

    /// <summary>
    /// Where each job's private temp directory is created; null (the default) is the system's temp location, through
    /// <see cref="Directory.CreateTempSubdirectory(string?)"/>. Tests point it at a folder of their own.
    /// </summary>
    internal string? TempDirectory { get; init; }

    internal TimeProvider Time { get; init; } = TimeProvider.System;

    /// <inheritdoc />
    public async Task<ServiceResponse<ActionResponse>> InitiateExportAsync(ExportSchemaDataRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SchemaName))
            return new ServiceResponse<ActionResponse>().SetErrorMessage(SchemaNameRequired).SetHttpStatusCode(400);

        // The token's project, never the body's (as the schema export).
        var context = BlocksContext.GetContext();
        var tenantId = context?.TenantId ?? string.Empty;
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);

        // One published-schema lookup; the schema's data collection is not read here (P1).
        if (await FindLiveEntityAsync(tenantId, request.SchemaName, cancellationToken) is null)
            return new ServiceResponse<ActionResponse>().SetErrorMessage(SchemaNotFound).SetHttpStatusCode(404);

        var fileId = Guid.NewGuid().ToString();
        await _messageClient.SendToConsumerAsync(new ConsumerMessage<SchemaDataExportEvent>
        {
            ConsumerName = GraphQlConstant.DataGatewayQueueName,
            Payload = new SchemaDataExportEvent
            {
                FileId = fileId,
                ProjectKey = tenantId,
                SchemaName = request.SchemaName,
                MessageCoRelationId = request.MessageCoRelationId,
                CallerUserId = context?.UserId ?? string.Empty,
                CallerTenantId = context?.OriginalTenantId ?? string.Empty,
                CallerOrganizationId = context?.OrganizationId ?? string.Empty,
            },
        });

        LogInitiated(_logger, fileId, tenantId, request.SchemaName);
        return new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true, ItemId = fileId });
    }

    /// <inheritdoc />
    public async Task<SchemaDataExportFile> BuildExportFileAsync(SchemaDataExportEvent exportEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exportEvent);
        ArgumentException.ThrowIfNullOrWhiteSpace(exportEvent.ProjectKey);

        var live = await FindLiveEntityAsync(exportEvent.ProjectKey, exportEvent.SchemaName, cancellationToken)
            ?? throw new SchemaDataExportException("The schema is not an entity of the project's live published version.");
        if (string.IsNullOrWhiteSpace(live.Entity.CollectionName))
            throw new SchemaDataExportException("The published entity has no collection.");

        var piiPaths = SchemaDataPiiPaths.Collect(live.Entity, live.Dtos);
        var writer = new SchemaDataRecordWriter(live.Entity, piiPaths, live.Dtos);
        var exportedAt = Time.GetUtcNow().UtcDateTime;
        var fileName = $"{exportEvent.SchemaName}_data_{exportedAt.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}.json";

        // Temp names never come from the event. The records go to a first file while they are counted; the final file is
        // the header with the exact count, then that file copied as a stream (§6.5). Neither is held in memory (P3).
        // Both live in a directory of this job's own that only the process's user can read, write or list.
        var jobDirectory = SchemaDataExportTempFiles.CreateJobDirectory(TempDirectory);
        var recordsPath = System.IO.Path.Combine(jobDirectory, "records.tmp");
        var finalPath = System.IO.Path.Combine(jobDirectory, "export.json.tmp");
        try
        {
            var count = await WriteRecordsAsync(recordsPath, exportEvent.ProjectKey, live.Entity.CollectionName, writer, cancellationToken);
            await WriteFileAsync(finalPath, recordsPath, exportEvent.SchemaName, exportedAt, count, piiPaths, cancellationToken);
            var length = new FileInfo(finalPath).Length;
            LogBuilt(_logger, exportEvent.FileId, exportEvent.ProjectKey, exportEvent.SchemaName, count);
            return new SchemaDataExportFile(finalPath, fileName, length, count, piiPaths, jobDirectory);
        }
        catch
        {
            SchemaDataExportTempFiles.DeleteDirectory(jobDirectory);
            throw;
        }
        finally
        {
            SchemaDataExportTempFiles.Delete(recordsPath);
        }
    }

    /// <summary>
    /// Every record whose <c>IsDeleted</c> is not true, in <c>_id</c> order, as one JSON array; one batch in memory at a
    /// time. Returns how many were written.
    /// </summary>
    private async Task<long> WriteRecordsAsync(string path, string projectKey, string collectionName, SchemaDataRecordWriter writer, CancellationToken cancellationToken)
    {
        var filter = new BsonDocument(nameof(GraphQlBaseEntity.IsDeleted), new BsonDocument("$ne", true));
        var sort = new BsonDocument(GraphQlConstant.DbEntityIdFieldName, 1);
        long count = 0;

        await using var stream = NewFile(path);
        await using var json = new Utf8JsonWriter(stream);
        json.WriteStartArray();
        await foreach (var batch in _records.ReadBatchesAsync(projectKey, collectionName, filter, sort, writer.Projection, BatchSize, cancellationToken))
        {
            foreach (var record in batch)
                writer.Write(json, record);
            count += batch.Count;
            await json.FlushAsync(cancellationToken);
        }

        json.WriteEndArray();
        await json.FlushAsync(cancellationToken);
        return count;
    }

    /// <summary>The header properties, then <c>records</c>: the records file copied as it is.</summary>
    private static async Task WriteFileAsync(string path, string recordsPath, string schemaName, DateTime exportedAt, long count,
        IReadOnlyList<string> piiPaths, CancellationToken cancellationToken)
    {
        await using var stream = NewFile(path);
        await using (var header = new Utf8JsonWriter(stream))
        {
            header.WriteStartObject();
            header.WriteString("format", Format);
            header.WriteNumber("formatVersion", FormatVersion);
            header.WriteString("schemaName", schemaName);
            header.WriteString("exportedAt", exportedAt.ToString(ExportedAtFormat, CultureInfo.InvariantCulture));
            header.WriteNumber("count", count);
            header.WriteStartArray("piiFieldsOmitted");
            foreach (var piiPath in piiPaths)
                header.WriteStringValue(piiPath);
            header.WriteEndArray();
            // The writer stops after the property name: its value, the records file, is copied in as it is, then the
            // object is closed.
            header.WritePropertyName("records");
            await header.FlushAsync(cancellationToken);
        }

        await using (var records = new FileStream(recordsPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await records.CopyToAsync(stream, cancellationToken);
        stream.WriteByte((byte)'}');
        await stream.FlushAsync(cancellationToken);
    }

    private static FileStream NewFile(string path) =>
        new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 81920, FileOptions.Asynchronous);

    /// <inheritdoc />
    public async Task InsertExportRecordAsync(SchemaDataExportEvent exportEvent, SchemaDataExportFile file)
    {
        ArgumentNullException.ThrowIfNull(exportEvent);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentException.ThrowIfNullOrWhiteSpace(exportEvent.ProjectKey);

        var record = AuditLogDocument.Build(
            action: AuditLogDocument.ActionSchemaDataExport,
            resourceType: AuditLogDocument.ResourceTypeSchemaExport,
            resourceId: exportEvent.FileId,
            userId: exportEvent.CallerUserId ?? string.Empty,
            tenantId: exportEvent.ProjectKey,
            detail: new Dictionary<string, string>
            {
                ["FileName"] = file.FileName,
                ["SchemaName"] = exportEvent.SchemaName,
                ["RecordCount"] = file.RecordCount.ToString(CultureInfo.InvariantCulture),
                ["PiiFieldsOmitted"] = JsonSerializer.Serialize(file.PiiFieldsOmitted),
            },
            organizationId: exportEvent.CallerOrganizationId);
        await _dbRepository.InsertAsync(AuditLogDocument.CollectionName, record, exportEvent.ProjectKey);
    }

    /// <summary>
    /// The entity named <paramref name="schemaName"/> (exact stored name) of the tenant's live published version, with the
    /// DTOs it nests; null when it is not a non-system entity of that version. Reads the entity's stored view, or the
    /// version's snapshot when the version has no views yet.
    /// </summary>
    private async Task<LiveEntity?> FindLiveEntityAsync(string tenantId, string schemaName, CancellationToken cancellationToken)
    {
        var version = await _versions.GetAsync(tenantId, cancellationToken);
        if (version <= 0)
            return null;

        var source = await _views.HasVersionAsync(tenantId, version)
            ? await _views.LoadAsync(tenantId, version, schemaName)
            : await _snapshots.LoadAsync(tenantId, version, cancellationToken);
        var entity = source?.SchemaDefinitions.FirstOrDefault(s =>
            s.SchemaType == SchemaType.Entity && !s.IsSystemEntity && string.Equals(s.SchemaName, schemaName, StringComparison.Ordinal));
        if (entity is null)
            return null;

        // As EntityViewBuilder resolves a field's Type to its DTO.
        var dtos = new Dictionary<string, SchemaDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var dto in source!.SchemaDefinitions.Where(s => s.SchemaType == SchemaType.Dto && !string.IsNullOrEmpty(s.SchemaName)))
            dtos.TryAdd(dto.SchemaName, dto);
        return new LiveEntity(entity, dtos);
    }

    private sealed record LiveEntity(SchemaDefinition Entity, IReadOnlyDictionary<string, SchemaDefinition> Dtos);

    [LoggerMessage(Level = LogLevel.Information, Message = "Schema data export initiated: fileId={FileId}, projectKey={ProjectKey}, schemaName={SchemaName}")]
    private static partial void LogInitiated(ILogger logger, string fileId, string projectKey, string schemaName);

    [LoggerMessage(Level = LogLevel.Information, Message = "Schema data export file built: fileId={FileId}, projectKey={ProjectKey}, schemaName={SchemaName}, records={RecordCount}")]
    private static partial void LogBuilt(ILogger logger, string fileId, string projectKey, string schemaName, long recordCount);
}

/// <summary>A schema data export job that cannot go on; the message names no record value.</summary>
public sealed class SchemaDataExportException(string message) : Exception(message);
