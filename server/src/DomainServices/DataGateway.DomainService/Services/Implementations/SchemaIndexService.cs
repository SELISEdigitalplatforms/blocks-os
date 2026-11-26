using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Validators;
using MongoDB.Bson;
using MongoDB.Driver;
using Blocks.Genesis.Entities.Data;
using Blocks.Genesis.DataAccess.Evaluation;
using SortDirection = DataGateway.DomainService.Models.SortDirection;

namespace DataGateway.DomainService.Services;

/// <summary>
/// Manages MongoDB indexes defined on an Entity-type schema's data collection.
/// </summary>
public class SchemaIndexService : ISchemaIndexService
{
    /// <summary>Shared with SchemaDefinitionService's IsUniqueData auto-index reconciliation.</summary>
    internal const int MaxIndexesPerSchema = 15;

    private readonly IDbRepository _repository;
    private readonly IRequestValidator _requestValidator;
    private readonly ISchemaChangeLogService _schemaChangeLogService;

    public SchemaIndexService(
        IDbRepository repository,
        IRequestValidator requestValidator,
        ISchemaChangeLogService schemaChangeLogService)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _requestValidator = requestValidator ?? throw new ArgumentNullException(nameof(requestValidator));
        _schemaChangeLogService = schemaChangeLogService ?? throw new ArgumentNullException(nameof(schemaChangeLogService));
    }

    public Task<ServiceResponse<ActionResponse>> CreateIndexAsync(CreateSchemaIndexRequest request) =>
        CreateIndexAsync(request, string.Empty, notify: true);

    public async Task<ServiceResponse<ActionResponse>> CreateIndexAsync(CreateSchemaIndexRequest request, string databaseName, bool notify)
    {
        var validationResult = await _requestValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
            return new ServiceResponse<ActionResponse>().SetErrors(validationResult.Errors);

        var schema = await _repository.GetItemAsync<SchemaDefinition>(request.SchemaDefinitionItemId, databaseName);
        if (schema == null || schema.IsSystemEntity)
            return new ServiceResponse<ActionResponse>().SetErrorMessage("SCHEMA_NOT_FOUND").SetHttpStatusCode(404);

        if (schema.SchemaType != SchemaType.Entity)
            return new ServiceResponse<ActionResponse>().SetErrorMessage("SCHEMA_TYPE_NOT_INDEXABLE").SetHttpStatusCode(400);

        var ineligibleFieldNames = request.Fields
            .Where(f => !IsFieldIndexable(schema, f.FieldName))
            .Select(f => f.FieldName)
            .ToList();
        if (ineligibleFieldNames.Count > 0)
            return new ServiceResponse<ActionResponse>()
                .SetErrorMessage($"FIELD_NOT_INDEXABLE: {string.Join(", ", ineligibleFieldNames)}")
                .SetHttpStatusCode(400);

        var existingIndexes = await GetIndexEntitiesAsync(schema.ItemId, databaseName);
        if (existingIndexes.Count >= MaxIndexesPerSchema)
            return new ServiceResponse<ActionResponse>().SetErrorMessage("INDEX_LIMIT_REACHED").SetHttpStatusCode(400);

        var keys = request.Fields
            .Select(f => (f.FieldName, Direction: f.Direction == SortDirection.DESC ? -1 : 1))
            .ToList();
        var indexName = string.IsNullOrWhiteSpace(request.Name)
            ? BuildIndexName(keys)
            : request.Name.Trim();

        if (existingIndexes.Any(i => i.Name == indexName || HasSameKeys(i, keys)))
            return new ServiceResponse<ActionResponse>().SetErrorMessage("INDEX_ALREADY_EXISTS").SetHttpStatusCode(409);

        try
        {
            await _repository.CreateIndexAsync(schema.CollectionName, keys, request.IsUnique, indexName, databaseName);
        }
        catch (MongoCommandException ex) when (ex.Code == 11000 || ex.Message.Contains("E11000", StringComparison.OrdinalIgnoreCase))
        {
            return new ServiceResponse<ActionResponse>().SetErrorMessage("UNIQUE_INDEX_CONFLICT").SetHttpStatusCode(409);
        }

        var indexDefinition = new SchemaIndexDefinition
        {
            SchemaDefinitionItemId = schema.ItemId,
            Name = indexName,
            IsUnique = request.IsUnique,
            Fields = keys.Select(k => new IndexFieldSpec { FieldName = k.FieldName, Direction = k.Direction }).ToList()
        };
        indexDefinition.InjectDefaultValue();
        var inserted = await _repository.InsertAsync(indexDefinition, databaseName);
        await _schemaChangeLogService.CreateSchemaChangeLogAsync(schema.ItemId, SchemaChangeType.SchemaIndexCreate, databaseName);
        if (notify)
            await _schemaChangeLogService.NotifyChangedAsync(schema, SchemaChangeType.SchemaIndexCreate);

        return new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true, ItemId = inserted.ItemId });
    }

    public Task<ServiceResponse<SchemaIndexListResponse>> GetIndexesAsync(string schemaDefinitionItemId) =>
        GetIndexesAsync(schemaDefinitionItemId, string.Empty);

    public async Task<ServiceResponse<SchemaIndexListResponse>> GetIndexesAsync(string schemaDefinitionItemId, string databaseName)
    {
        var schema = await _repository.GetItemAsync<SchemaDefinition>(schemaDefinitionItemId, databaseName);
        if (schema == null || schema.IsSystemEntity)
            return new ServiceResponse<SchemaIndexListResponse>().SetErrorMessage("SCHEMA_NOT_FOUND").SetHttpStatusCode(404);

        var indexes = await GetIndexEntitiesAsync(schema.ItemId, databaseName);
        var response = new SchemaIndexListResponse
        {
            Indexes = indexes.Select(MapToResponse).ToList(),
            SystemIndexes = await GetSystemIndexesAsync(schema, databaseName),
        };
        return new ServiceResponse<SchemaIndexListResponse>().SetSuccess(response);
    }

    /// <summary>
    /// The automatic 2dsphere indexes that actually exist in MongoDB, reported from the live index
    /// list rather than inferred from the field list, so an index that failed to build is not shown.
    /// Listing is best-effort: a failure yields none instead of failing the whole index list.
    /// </summary>
    private async Task<List<SchemaIndexResponse>> GetSystemIndexesAsync(SchemaDefinition schema, string databaseName)
    {
        if (schema.SchemaType != SchemaType.Entity)
            return [];

        var geoFields = schema.Fields.Where(f => f.Type == GeoJsonValidator.TypeName && !f.IsArray).ToList();
        if (geoFields.Count == 0)
            return [];

        List<string> existing;
        try
        {
            existing = await _repository.ListIndexNamesAsync(schema.CollectionName, databaseName) ?? [];
        }
        catch (MongoException)
        {
            return [];
        }

        return geoFields
            .Where(f => existing.Contains(GeoJsonIndexName(f.Name)))
            .Select(f => new SchemaIndexResponse
            {
                ItemId = $"system:{GeoJsonIndexName(f.Name)}",
                Name = GeoJsonIndexName(f.Name),
                IsUnique = false,
                Fields = [new IndexFieldResponse { FieldName = f.Name, Direction = SortDirection.ASC }],
            })
            .ToList();
    }

    public Task<ServiceResponse<ActionResponse>> DeleteIndexAsync(string itemId) =>
        DeleteIndexAsync(itemId, string.Empty, notify: true);

    public async Task<ServiceResponse<ActionResponse>> DeleteIndexAsync(string itemId, string databaseName, bool notify)
    {
        var indexDefinition = await _repository.GetItemAsync<SchemaIndexDefinition>(itemId, databaseName);
        if (indexDefinition == null)
            return new ServiceResponse<ActionResponse>().SetErrorMessage("INDEX_NOT_FOUND").SetHttpStatusCode(404);

        var schema = await _repository.GetItemAsync<SchemaDefinition>(indexDefinition.SchemaDefinitionItemId, databaseName);
        if (schema is { IsSystemEntity: true })
            return new ServiceResponse<ActionResponse>().SetErrorMessage("INDEX_NOT_FOUND").SetHttpStatusCode(404);
        if (schema != null)
            await _repository.DropIndexAsync(schema.CollectionName, indexDefinition.Name, databaseName);

        var filter = Builders<SchemaIndexDefinition>.Filter.Eq(x => x.ItemId, indexDefinition.ItemId);
        await _repository.DeleteAsync(filter, databaseName);
        await _schemaChangeLogService.CreateSchemaChangeLogAsync(indexDefinition.SchemaDefinitionItemId, SchemaChangeType.SchemaIndexDelete, databaseName);
        if (notify && schema is not null)
            await _schemaChangeLogService.NotifyChangedAsync(schema, SchemaChangeType.SchemaIndexDelete);

        return new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true, ItemId = indexDefinition.ItemId });
    }

    /// <summary>
    /// Eligible fields mirror the existing IsUniqueData filter in MutationService, minus its
    /// array exclusion: this feature explicitly supports multikey (array) indexes, only
    /// non-scalar types are excluded. IsReferenceField is not checked here: it is set on every
    /// field denormalized from a referenced schema (see SchemaDefinitionReferenceHelper), including
    /// scalar leaves like "Assignee.email", so it cannot distinguish those from actual reference
    /// fields (e.g. "Assignee" itself) — the latter are already excluded by the scalar check below.
    /// GeoJson is scalar but excluded too: its 2dsphere index is created and dropped automatically
    /// by SchemaDefinitionService, so a manual index on it is never the right flow.
    /// </summary>
    private static bool IsFieldIndexable(SchemaDefinition schema, string fieldName)
    {
        var field = schema.Fields.FirstOrDefault(f => f.Name == fieldName);
        return field != null
            && SchemaTypeHelper.IsScalar(field.Type)
            && field.Type != GeoJsonValidator.TypeName;
    }

    /// <summary>Deterministic per field; shared with SchemaDefinitionService, which creates the index.</summary>
    internal static string GeoJsonIndexName(string fieldName) => $"{fieldName}_2dsphere";

    /// <summary>The name an index gets when none is given; shared with the import review, which lists the IsUniqueData index it would create.</summary>
    internal static string BuildIndexName(List<(string FieldName, int Direction)> keys) =>
        string.Join("_", keys.Select(k => $"{k.FieldName}_{k.Direction}"));

    private static bool HasSameKeys(SchemaIndexDefinition index, List<(string FieldName, int Direction)> keys) =>
        index.Fields.Count == keys.Count &&
        index.Fields.Zip(keys).All(pair =>
            pair.First.FieldName == pair.Second.FieldName && pair.First.Direction == pair.Second.Direction);

    private async Task<List<SchemaIndexDefinition>> GetIndexEntitiesAsync(string schemaDefinitionItemId, string databaseName)
    {
        var filter = new BsonDocument(nameof(SchemaIndexDefinition.SchemaDefinitionItemId), schemaDefinitionItemId);
        return await _repository.GetItemsAsync<SchemaIndexDefinition>(filter, null, null, 0, 1000, databaseName);
    }

    private static SchemaIndexResponse MapToResponse(SchemaIndexDefinition index) => new()
    {
        ItemId = index.ItemId,
        Name = index.Name,
        IsUnique = index.IsUnique,
        CreatedDate = index.CreatedDate,
        Fields = index.Fields.Select(f => new IndexFieldResponse
        {
            FieldName = f.FieldName,
            Direction = f.Direction < 0 ? SortDirection.DESC : SortDirection.ASC
        }).ToList()
    };
}
