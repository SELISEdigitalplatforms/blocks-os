using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Notifications;
using DataGateway.DomainService.Repositories;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Blocks.Genesis.Entities.Data;

namespace DataGateway.DomainService.Services;

public class SchemaChangeLogService : ISchemaChangeLogService
{
    private readonly IDbRepository _repository;
    private readonly ILogger<SchemaChangeLogService> _logger;
    private readonly ISchemaChangeNotifier? _notifier;
    public SchemaChangeLogService(IDbRepository repository, ILogger<SchemaChangeLogService> logger, ISchemaChangeNotifier? notifier = null)
    {
        _notifier = notifier;
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task<SchemaChangeLog> CreateSchemaChangeLogAsync(string schemaId, SchemaChangeType changeType, CancellationToken cancellationToken = default) =>
        CreateSchemaChangeLogAsync(schemaId, changeType, string.Empty, cancellationToken);

    public async Task<SchemaChangeLog> CreateSchemaChangeLogAsync(string schemaId, SchemaChangeType changeType, string databaseName, CancellationToken cancellationToken = default)
    {
        try
        {
            var log = new SchemaChangeLog
            {
                SchemaId = schemaId,
                ChangeType = changeType,
                DoesServerAdaptChanges = false
            };
            log.InjectDefaultValue();
            var result = await _repository.InsertAsync(log, databaseName);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred while creating schema change log for schema: {SchemaId}", LogMasking.OneLine(schemaId));
            return null;
        }
    }

    public Task NotifyChangedAsync(SchemaDefinition schema, SchemaChangeType changeType) =>
        _notifier is null ? Task.CompletedTask : _notifier.NotifyChangedAsync(schema, changeType);

    public async Task<ServiceResponse<List<SchemaChangeLog>>> GetUnadaptedSchemaChangeLogsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var filter = Builders<SchemaChangeLog>.Filter.Eq(x => x.DoesServerAdaptChanges, false);
            var items = await _repository.GetItemsAsync<SchemaChangeLog, SchemaChangeLog>(filter, databaseName: "");
            return new ServiceResponse<List<SchemaChangeLog>>().SetSuccess(items);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred while getting unadapted schema change logs");
            return new ServiceResponse<List<SchemaChangeLog>>().SetErrorMessage("Error occurred while getting unadapted schema change logs");
        }
    }
}
