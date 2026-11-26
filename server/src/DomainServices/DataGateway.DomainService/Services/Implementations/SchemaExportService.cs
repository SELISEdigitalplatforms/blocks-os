using Blocks.Genesis;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Mappers;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Repositories;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Blocks.Genesis.Entities.Data;

namespace DataGateway.DomainService.Services;

public class SchemaExportService : ISchemaExportService
{
    private readonly IMessageClient _messageClient;
    private readonly IDbRepository _dbRepository;
    private readonly ILogger<SchemaExportService> _logger;

    public SchemaExportService(
        IMessageClient messageClient,
        IDbRepository dbRepository,
        ILogger<SchemaExportService> logger)
    {
        _messageClient = messageClient;
        _dbRepository = dbRepository;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<ServiceResponse<ActionResponse>> InitiateExportAsync(ExportSchemaRequest request)
    {
        var fileId = Guid.NewGuid().ToString();
        var context = BlocksContext.GetContext();
        var tenantId = context?.TenantId ?? string.Empty;
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);

        await _messageClient.SendToConsumerAsync(new ConsumerMessage<SchemaExportEvent>
        {
            ConsumerName = GraphQlConstant.DataGatewayQueueName,
            Payload = new SchemaExportEvent
            {
                FileId = fileId,
                ProjectKey = tenantId,
                MessageCoRelationId = request.MessageCoRelationId,
                ExportOption = request.ExportOption,
                SchemaNames = request.SchemaNames is { Count: > 0 } names ? [.. names] : null,
                CallerUserId = context?.UserId ?? string.Empty,
                CallerTenantId = context?.OriginalTenantId ?? string.Empty,
                CallerOrganizationId = context?.OrganizationId ?? string.Empty
            }
        });

        _logger.LogInformation("Schema export initiated: fileId={FileId}, projectKey={ProjectKey}", fileId, tenantId);
        return new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true, ItemId = fileId });
    }

    /// <inheritdoc />
    public async Task<(byte[] JsonBytes, string FileName)> BuildExportBytesAsync(SchemaExportEvent exportEvent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportEvent.ProjectKey);
        var exportedAt = DateTime.UtcNow;
        var fileName = $"schema_export_{exportedAt:yyyyMMddHHmmss}.json";
        var option = exportEvent.ExportOption & SchemaExportOption.All;

        // One unpaged read per collection, so nothing is ever cut off. ProjectKey is a routing key (selects the DB),
        // not a stored document field. System entities (the platform services' own collections) are never exported,
        // even when named; an unknown name selects nothing.
        var schemaFilter = Builders<SchemaDefinition>.Filter.Ne(s => s.IsSystemEntity, true);
        if (exportEvent.SchemaNames is { Count: > 0 } names)
            schemaFilter &= Builders<SchemaDefinition>.Filter.In(s => s.SchemaName, names);
        var schemas = (await _dbRepository.GetItemsAsync<SchemaDefinition, SchemaDefinition>(schemaFilter, null, exportEvent.ProjectKey))
            .OrderBy(s => s.SchemaName, StringComparer.Ordinal)
            .ToList();

        var schemaNames = schemas.Select(s => s.SchemaName).Distinct().ToList();
        var schemaIds = schemas.Select(s => s.ItemId).Distinct().ToList();

        // Policies (RLS and CLS) only with AccessPolicies; for a Schema-only export the access levels on
        // SchemaDefinition itself are enough.
        var allPolicies = option.HasFlag(SchemaExportOption.AccessPolicies) && schemas.Count > 0
            ? await _dbRepository.GetItemsAsync<DataAccessPolicy, DataAccessPolicy>(
                Builders<DataAccessPolicy>.Filter.In(p => p.SchemaName, schemaNames), null, exportEvent.ProjectKey)
            : [];

        var allValidations = option.HasFlag(SchemaExportOption.ValidationRules) && schemas.Count > 0
            ? await _dbRepository.GetItemsAsync<DataValidation, DataValidation>(
                Builders<DataValidation>.Filter.In(v => v.SchemaId, schemaIds), null, exportEvent.ProjectKey)
            : [];

        var allIndexes = option.HasFlag(SchemaExportOption.Indexes) && schemas.Count > 0
            ? await _dbRepository.GetItemsAsync<SchemaIndexDefinition, SchemaIndexDefinition>(
                Builders<SchemaIndexDefinition>.Filter.In(i => i.SchemaDefinitionItemId, schemaIds), null, exportEvent.ProjectKey)
            : [];

        var exportDocuments = schemas.MapToExportDocuments(allPolicies, allValidations, option, allIndexes);
        var jsonBytes = SchemaExchangeCodec.Write(exportDocuments, option, exportedAt);

        _logger.LogInformation("BuildExportBytesAsync: Built {Count} export documents for fileId={FileId}", exportDocuments.Count, exportEvent.FileId);
        return (jsonBytes, fileName);
    }

    /// <inheritdoc />
    public async Task InsertExportRecordAsync(SchemaExportEvent exportEvent, string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportEvent.ProjectKey);
        var context = BlocksContext.GetContext();
        var record = AuditLogDocument.Build(
            action: AuditLogDocument.ActionSchemaExport,
            resourceType: AuditLogDocument.ResourceTypeSchemaExport,
            resourceId: exportEvent.FileId,
            userId: context?.UserId ?? string.Empty,
            tenantId: exportEvent.ProjectKey,
            detail: new Dictionary<string, string>
            {
                ["FileName"] = fileName,
                ["ExportOption"] = exportEvent.ExportOption.ToString()
            },
            organizationId: context?.OrganizationId);
        await _dbRepository.InsertAsync(AuditLogDocument.CollectionName, record, exportEvent.ProjectKey);
        _logger.LogInformation("InsertExportRecordAsync: Record created for fileId={FileId}", exportEvent.FileId);
    }

}
