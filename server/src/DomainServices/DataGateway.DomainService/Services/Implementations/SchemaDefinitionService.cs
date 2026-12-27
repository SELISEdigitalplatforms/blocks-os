using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Mappers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Validators;
using FluentValidation;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Blocks.Genesis.Entities.Data;
using SortDirection = DataGateway.DomainService.Models.SortDirection;
using Blocks.Genesis.DataAccess.Rules;

namespace DataGateway.DomainService.Services;

/// <summary>
/// Service for CRUD operations on schema definitions and field definitions.
/// </summary>
public class SchemaDefinitionService : ISchemaDefinitionService
{
    private readonly IDbRepository _repository;
    private readonly IRequestValidator _requestValidator;
    private readonly ISchemaChangeLogService _schemaChangeLogService;
    private readonly SchemaDefinitionReferenceHelper _referenceHelper;
    private readonly ISchemaIndexService _schemaIndexService;
    private readonly ILogger<SchemaDefinitionService> _logger;
    private readonly ILiveSchemaCatalog? _liveSchemaCatalog;

    public SchemaDefinitionService(
        IDbRepository repository,
        IRequestValidator requestValidator,
        ISchemaChangeLogService schemaChangeLogService,
        SchemaDefinitionReferenceHelper referenceHelper,
        ISchemaIndexService schemaIndexService,
        ILogger<SchemaDefinitionService> logger,
        ILiveSchemaCatalog? liveSchemaCatalog = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _requestValidator = requestValidator ?? throw new ArgumentNullException(nameof(requestValidator));
        _schemaChangeLogService = schemaChangeLogService ?? throw new ArgumentNullException(nameof(schemaChangeLogService));
        _referenceHelper = referenceHelper ?? throw new ArgumentNullException(nameof(referenceHelper));
        _schemaIndexService = schemaIndexService ?? throw new ArgumentNullException(nameof(schemaIndexService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _liveSchemaCatalog = liveSchemaCatalog;
    }

    /// <inheritdoc />
    public async Task<ServiceResponse<ActionResponse>> CreateSchemaAsync(CreateSchemaRequest request)
    {
        var validationResult = await _requestValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
            return new ServiceResponse<ActionResponse>().SetErrors(validationResult.Errors);

        if (await IsSchemaNameExistsAsync(request.SchemaName))
            return new ServiceResponse<ActionResponse>().SetErrorMessage("Schema with the same name already exists").SetHttpStatusCode(400);

        if (IsReservedPlatformCollection(request.CollectionName, request.SchemaType) || await IsSystemCollectionNameAsync(request.CollectionName, request.SchemaType))
            return new ServiceResponse<ActionResponse>().SetErrorMessage($"Collection name '{request.CollectionName}' is reserved by a system entity").SetHttpStatusCode(400);

        var collidingSchemaName = await FindCollidingSchemaNameAsync(request.SchemaName, excludeItemId: null);
        if (collidingSchemaName is not null)
            return new ServiceResponse<ActionResponse>().SetErrorMessage($"Schema name '{request.SchemaName}' conflicts with the GraphQL types generated for existing schema '{collidingSchemaName}'").SetHttpStatusCode(400);

        var collectionOwner = await FindCollectionNameOwnerAsync(request.CollectionName, request.SchemaType, excludeItemId: null);
        if (collectionOwner is not null)
            return CollectionNameInUseResponse(request.CollectionName, collectionOwner);

        var schema = new SchemaDefinition
        {
            CollectionName = request.CollectionName, SchemaName = request.SchemaName, SchemaType = request.SchemaType,
            Description = SchemaDescription.Normalize(request.Description),
        };
        schema.InjectDefaultValue();
        if (request.SchemaType == SchemaType.Entity)
            schema.AddDefaultFields();

        var result = await _repository.InsertAsync<SchemaDefinition>(schema);
        await _schemaChangeLogService.CreateSchemaChangeLogAsync(result.ItemId, SchemaChangeType.SchemaCreate);
        await _schemaChangeLogService.NotifyChangedAsync(schema, SchemaChangeType.SchemaCreate);
        _logger.LogInformation("Schema created: {SchemaName}, ItemId: {ItemId}", LogMasking.OneLine(schema.SchemaName), result.ItemId);
        return new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true, ItemId = result.ItemId });
    }

    /// <inheritdoc />
    public async Task<ServiceResponse<ActionResponse>> UpdateSchemaAsync(UpdateSchemaRequest request)
    {
        var validationResult = await _requestValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
            return new ServiceResponse<ActionResponse>().SetErrors(validationResult.Errors);

        var schema = await _repository.GetItemAsync<SchemaDefinition>(request.ItemId);
        if (schema is null || schema.IsSystemEntity)
            return SchemaNotFoundResponse();

        if (await IsSchemaNameExistsAsync(request.SchemaName, schema.ItemId))
            return new ServiceResponse<ActionResponse>().SetErrorMessage("Schema with the same name already exists").SetHttpStatusCode(400);

        if (IsReservedPlatformCollection(request.CollectionName, request.SchemaType, schema) || await IsSystemCollectionNameAsync(request.CollectionName, request.SchemaType))
            return new ServiceResponse<ActionResponse>().SetErrorMessage($"Collection name '{request.CollectionName}' is reserved by a system entity").SetHttpStatusCode(400);

        var collidingSchemaName = await FindCollidingSchemaNameAsync(request.SchemaName, schema.ItemId);
        if (collidingSchemaName is not null)
            return new ServiceResponse<ActionResponse>().SetErrorMessage($"Schema name '{request.SchemaName}' conflicts with the GraphQL types generated for existing schema '{collidingSchemaName}'").SetHttpStatusCode(400);

        // Resending the stored name unchanged (ordinal) skips the check, so schemas that already share a collection stay editable.
        if (!string.Equals(request.CollectionName, schema.CollectionName, StringComparison.Ordinal))
        {
            var collectionOwner = await FindCollectionNameOwnerAsync(request.CollectionName, request.SchemaType, schema.ItemId);
            if (collectionOwner is not null)
                return CollectionNameInUseResponse(request.CollectionName, collectionOwner);
        }

        var previousSchemaName = schema.SchemaName;
        schema.CollectionName = request.CollectionName;
        schema.SchemaName = request.SchemaName;
        schema.SchemaType = request.SchemaType;
        // Null: a caller that doesn't know descriptions keeps the stored one. Empty text removes it.
        if (request.Description is not null)
            schema.Description = SchemaDescription.Normalize(request.Description);
        schema.InjectDefaultValue();
        RenameVariablePrefix(schema, previousSchemaName);

        var result = await _repository.UpdateAsync(schema);
        await RenameReferenceTargetsAsync(previousSchemaName, schema.SchemaName);
        await RenamePolicyReferenceTargetsAsync(previousSchemaName, schema.SchemaName);
        await RenameValidationVariablePrefixAsync(schema.ItemId, previousSchemaName, schema.SchemaName);
        await _schemaChangeLogService.CreateSchemaChangeLogAsync(schema.ItemId, SchemaChangeType.SchemaUpdate);
        await _schemaChangeLogService.NotifyChangedAsync(schema, SchemaChangeType.SchemaUpdate);
        _logger.LogInformation("Schema updated: {SchemaName}", LogMasking.OneLine(schema.SchemaName));
        return new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true, ItemId = result.ItemId });
    }

    /// <inheritdoc />
    public async Task<ServiceResponse<ActionResponse>> SaveFieldDefinitionAsync(SaveFieldDefinitionRequest request)
    {
        var validationResult = await _requestValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
            return new ServiceResponse<ActionResponse>().SetErrors(validationResult.Errors);

        var schema = await _repository.GetItemAsync<SchemaDefinition>(request.SchemaDefinitionItemId);
        if (schema == null || schema.IsSystemEntity)
            return SchemaNotFoundResponse();

        var indexesResponse = await _schemaIndexService.GetIndexesAsync(schema.ItemId);
        var existingIndexes = indexesResponse.Data?.Indexes ?? [];

        // Captured before the deletion and merge below rewrite schema.Fields, so the geospatial
        // reconciliation can tell which fields were GeoJson beforehand.
        var previousGeoJsonFieldNames = schema.Fields
            .Where(IsGeoIndexed)
            .Select(f => f.Name)
            .ToHashSet();

        if (request.DeletableFieldNames?.Length > 0)
        {
            var blockingIndexNames = await RemoveDeletedFieldsAsync(schema, request.DeletableFieldNames, existingIndexes);
            if (blockingIndexNames.Count > 0)
                return new ServiceResponse<ActionResponse>()
                    .SetErrorMessage($"FIELD_USED_BY_INDEX: {string.Join(", ", blockingIndexNames.Distinct())}")
                    .SetHttpStatusCode(400);
        }

        // Captured before the merge below overwrites IsUniqueData, so the reconciliation step can
        // tell an actual on/off transition apart from a field that was already (or still isn't)
        // unique — see ReconcileUniqueFieldIndexesAsync for why that distinction matters.
        var wasUniqueByFieldName = request.Fields.ToDictionary(
            f => f.Name,
            f => schema.Fields.FirstOrDefault(existing => existing.Name == f.Name)?.IsUniqueData ?? false);

        foreach (var field in request.Fields)
            MergeField(schema, field);

        await _referenceHelper.AddReferenceInnerFieldsToSchemaAsync(schema);
        await _repository.UpdateAsync(schema);
        await _schemaChangeLogService.CreateSchemaChangeLogAsync(schema.ItemId, SchemaChangeType.SchemaFieldUpdate);
        await _schemaChangeLogService.NotifyChangedAsync(schema, SchemaChangeType.SchemaFieldUpdate);
        await ReconcileUniqueFieldIndexesAsync(schema, existingIndexes, request.Fields, wasUniqueByFieldName);
        await ReconcileGeoJsonFieldIndexesAsync(schema, request, previousGeoJsonFieldNames);
        await _referenceHelper.ApplyChangesToReferenceEntityFields(schema);
        return new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true, ItemId = schema.ItemId });
    }

    /// <summary>
    /// Removes the deleted fields, dropping each one's own IsUniqueData-managed index on the way. Returns the
    /// names of other indexes that use a deleted field; when there are any, nothing is removed.
    /// </summary>
    private async Task<List<string>> RemoveDeletedFieldsAsync(SchemaDefinition schema, string[] deletedNames, List<SchemaIndexResponse> existingIndexes)
    {
        var blockingIndexNames = new List<string>();
        var autoManagedIndexesToDrop = new List<SchemaIndexResponse>();

        foreach (var deletedName in deletedNames)
        {
            foreach (var index in existingIndexes.Where(i => i.Fields.Any(f => f.FieldName == deletedName)))
            {
                // A single-field unique index that exactly matches the field being deleted is
                // this field's own IsUniqueData-managed index (see ReconcileUniqueFieldIndexesAsync)
                // — it becomes moot once the field is gone, so it's dropped instead of blocking
                // the deletion. Any other index (compound, or a deliberate non-unique index)
                // still blocks, exactly as before.
                if (IsAutoManagedUniqueIndex(index, deletedName))
                    autoManagedIndexesToDrop.Add(index);
                else
                    blockingIndexNames.Add(index.Name);
            }
        }

        if (blockingIndexNames.Count > 0)
            return blockingIndexNames;

        foreach (var index in autoManagedIndexesToDrop.DistinctBy(i => i.ItemId))
        {
            await _schemaIndexService.DeleteIndexAsync(index.ItemId);
            existingIndexes.Remove(index);
        }

        schema.Fields = schema.Fields.Where(f => !deletedNames.Contains(f.Name)).ToList();
        return blockingIndexNames;
    }

    /// <summary>Applies one field of the properties table: updates the stored field, or adds it.</summary>
    private static void MergeField(SchemaDefinition schema, FieldDefinitionRequest field)
    {
        var existingField = schema.Fields.FirstOrDefault(f => f.Name == field.Name);
        if (existingField == null)
        {
            schema.Fields.Add(new FieldDefinition { Name = field.Name, Type = field.Type, IsArray = field.IsArray, EnumValues = field.EnumValues ?? [], IsPIIData = field.IsPIIData, IsUniqueData = field.IsUniqueData, Description = field.Description, RequiredOn = field.RequiredOn });
            return;
        }

        // The default is edited on its own (SetFieldDefaultAsync); a new type or list setting makes it meaningless.
        if (existingField.Type != field.Type || existingField.IsArray != field.IsArray)
            existingField.DefaultValue = null;
        existingField.Type = field.Type;
        existingField.IsArray = field.IsArray;
        existingField.EnumValues = field.EnumValues ?? [];
        existingField.IsPIIData = field.IsPIIData;
        existingField.IsUniqueData = field.IsUniqueData;
        existingField.Description = field.Description;
        existingField.RequiredOn = field.RequiredOn;
    }

    /// <summary>
    /// Keeps a real MongoDB <c>2dsphere</c> index on every top-level GeoJson field of an Entity
    /// schema, so near/within/intersects filters work the moment the field is declared. Unlike the
    /// IsUniqueData reconciliation this is driven by the field's current type, not a transition:
    /// creation is idempotent (the name is deterministic), so re-saving an unchanged field is a
    /// no-op and a GeoJson field that predates this feature gets its index on its next save. The
    /// index is dropped when the field is deleted or its type changes away from GeoJson.
    /// Array-typed GeoJson fields (isArray: true) are deliberately not indexed: MongoDB cannot
    /// build a 2dsphere index over an array of GeoJSON objects (it reads the array as a legacy
    /// coordinate pair and rejects the write with "Point must only contain numeric elements"), so
    /// creating one would make inserts into the collection fail. The geospatial operators
    /// ($geoWithin/$geoIntersects) do not need an index, so those fields still filter — by scan.
    /// The index is system-managed: it has no SchemaIndexDefinition row and does not count against
    /// SchemaIndexService.MaxIndexesPerSchema. SchemaIndexService reports it separately, read-only,
    /// as a system index.
    /// A failure is logged and does not fail the save, matching the unique-index precedent; a
    /// geospatial query on a field with no index then fails loudly inside MongoDB rather than
    /// returning an empty result.
    /// </summary>
    private async Task ReconcileGeoJsonFieldIndexesAsync(
        SchemaDefinition schema,
        SaveFieldDefinitionRequest request,
        HashSet<string> previousGeoJsonFieldNames)
    {
        var deleted = request.DeletableFieldNames ?? [];
        var currentGeoJsonFieldNames = request.Fields
            .Where(f => f.Type == GeoJsonValidator.TypeName && !f.IsArray)
            .Select(f => f.Name)
            .ToHashSet();

        var toDrop = previousGeoJsonFieldNames
            .Where(name => deleted.Contains(name) || (request.Fields.Any(f => f.Name == name) && !currentGeoJsonFieldNames.Contains(name)))
            .ToList();

        await ApplyGeoJsonIndexChangesAsync(schema, currentGeoJsonFieldNames, toDrop);
    }

    /// <summary>
    /// Whole-schema variant for create and update, where the request carries the complete field
    /// list rather than a delta: anything indexed before and not indexable now is dropped.
    /// </summary>
    private async Task ReconcileGeoJsonFieldIndexesAsync(
        SchemaDefinition schema,
        HashSet<string> previousGeoJsonFieldNames)
    {
        var current = schema.Fields.Where(IsGeoIndexed).Select(f => f.Name).ToHashSet();
        await ApplyGeoJsonIndexChangesAsync(schema, current, previousGeoJsonFieldNames.Where(n => !current.Contains(n)).ToList());
    }

    private async Task ApplyGeoJsonIndexChangesAsync(
        SchemaDefinition schema,
        HashSet<string> currentGeoJsonFieldNames,
        List<string> toDrop)
    {
        if (schema.SchemaType != SchemaType.Entity)
            return;

        foreach (var name in toDrop)
        {
            try
            {
                await _repository.DropIndexAsync(schema.CollectionName, GeoJsonIndexName(name));
            }
            catch (MongoCommandException ex) when (ex.Code == IndexNotFoundCode)
            {
                // Already gone (never created, or dropped by hand) — the goal state.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to drop 2dsphere index for field {FieldName} on schema {SchemaName}", name, LogMasking.OneLine(schema.SchemaName));
            }
        }

        foreach (var name in currentGeoJsonFieldNames)
        {
            try
            {
                await _repository.CreateGeoIndexAsync(schema.CollectionName, name, GeoJsonIndexName(name));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create 2dsphere index for field {FieldName} on schema {SchemaName}", name, LogMasking.OneLine(schema.SchemaName));
            }
        }
    }

    private static bool IsGeoIndexed(FieldDefinition field) =>
        field.Type == GeoJsonValidator.TypeName && !field.IsArray;

    /// <summary>MongoDB's IndexNotFound error code.</summary>
    private const int IndexNotFoundCode = 27;

    /// <summary>Deterministic per field, so re-saving an unchanged field never duplicates the index.</summary>
    internal static string GeoJsonIndexName(string fieldName) => SchemaIndexService.GeoJsonIndexName(fieldName);

    private static bool IsAutoManagedUniqueIndex(SchemaIndexResponse index, string fieldName) =>
        index.IsUnique && index.Fields.Count == 1 && index.Fields[0].FieldName == fieldName;

    /// <summary>
    /// Keeps a field's IsUniqueData flag in sync with a real MongoDB unique index on that field
    /// alone — but only in reaction to an actual on/off transition in this request, never by
    /// blanket-reconciling every field's current value. The frontend resubmits every field on
    /// every save, so scanning current values unconditionally would silently recreate an index a
    /// user had deliberately deleted from the Indexes tab the moment they saved any other field —
    /// deletion has to stay meaningful. Only applies to Entity schemas (Dto schemas have no backing
    /// data collection). Creation/deletion mechanics (field eligibility, the 15-index cap, duplicate
    /// detection, and the real MongoDB work) are entirely SchemaIndexService's responsibility — this
    /// method only decides *when* to call it. Per product decision, any failure it reports (a
    /// pre-existing duplicate index, the cap being reached, an ineligible field, or actual duplicate
    /// data in the collection) is skipped silently — the field save still succeeds, falling back to
    /// the existing app-level uniqueness check in MutationService.
    /// </summary>
    private async Task ReconcileUniqueFieldIndexesAsync(
        SchemaDefinition schema,
        List<SchemaIndexResponse> existingIndexes,
        List<FieldDefinitionRequest> touchedFields,
        Dictionary<string, bool> wasUniqueByFieldName)
    {
        if (schema.SchemaType != SchemaType.Entity)
            return;

        foreach (var touched in touchedFields)
        {
            var wasUnique = wasUniqueByFieldName.TryGetValue(touched.Name, out var prev) && prev;
            if (wasUnique == touched.IsUniqueData)
                continue; // steady state — no transition, nothing to reconcile

            var matchingIndex = existingIndexes.FirstOrDefault(i => IsAutoManagedUniqueIndex(i, touched.Name));

            if (!touched.IsUniqueData)
            {
                if (matchingIndex != null)
                {
                    await _schemaIndexService.DeleteIndexAsync(matchingIndex.ItemId);
                    existingIndexes.Remove(matchingIndex);
                }
                continue;
            }

            // Transitioned on. If a matching index already exists (e.g. created manually
            // beforehand), there's nothing to do.
            if (matchingIndex != null)
                continue;

            await _schemaIndexService.CreateIndexAsync(new CreateSchemaIndexRequest
            {
                SchemaDefinitionItemId = schema.ItemId,
                Fields = [new IndexFieldRequest { FieldName = touched.Name, Direction = SortDirection.ASC }],
                IsUnique = true
            });
        }
    }

    /// <inheritdoc />
    public async Task<ServiceResponse<ActionResponse>> CreateSchemaDefinitionAsync(CreateSchemaDefinitionRequest request)
    {
        var validationResult = await _requestValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
            return new ServiceResponse<ActionResponse>().SetErrors(validationResult.Errors);

        if (await IsSchemaNameExistsAsync(request.SchemaName))
            return new ServiceResponse<ActionResponse>().SetErrorMessage("Schema with the same name already exists").SetHttpStatusCode(400);

        if (IsReservedPlatformCollection(request.CollectionName, request.SchemaType) || await IsSystemCollectionNameAsync(request.CollectionName, request.SchemaType))
            return new ServiceResponse<ActionResponse>().SetErrorMessage($"Collection name '{request.CollectionName}' is reserved by a system entity").SetHttpStatusCode(400);

        var collidingSchemaName = await FindCollidingSchemaNameAsync(request.SchemaName, excludeItemId: null);
        if (collidingSchemaName is not null)
            return new ServiceResponse<ActionResponse>().SetErrorMessage($"Schema name '{request.SchemaName}' conflicts with the GraphQL types generated for existing schema '{collidingSchemaName}'").SetHttpStatusCode(400);

        var collectionOwner = await FindCollectionNameOwnerAsync(request.CollectionName, request.SchemaType, excludeItemId: null);
        if (collectionOwner is not null)
            return CollectionNameInUseResponse(request.CollectionName, collectionOwner);

        var schema = new SchemaDefinition
        {
            CollectionName = request.CollectionName,
            Fields = request.Fields?.Select(f => new FieldDefinition { Name = f.Name, Type = f.Type, IsArray = f.IsArray, EnumValues = f.EnumValues ?? [], IsPIIData = f.IsPIIData, IsUniqueData = f.IsUniqueData, Description = f.Description, RequiredOn = f.RequiredOn }).ToList() ?? [],
            SchemaName = request.SchemaName,
            SchemaType = request.SchemaType
        };
        schema.InjectDefaultValue();
        if (request.SchemaType == SchemaType.Entity)
            schema.AddDefaultFields();

        await _referenceHelper.AddReferenceInnerFieldsToSchemaAsync(schema);
        var result = await _repository.InsertAsync<SchemaDefinition>(schema);
        await _schemaChangeLogService.CreateSchemaChangeLogAsync(schema.ItemId, SchemaChangeType.SchemaCreate);
        await _schemaChangeLogService.NotifyChangedAsync(schema, SchemaChangeType.SchemaCreate);
        await ReconcileGeoJsonFieldIndexesAsync(schema, []);
        return new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true, ItemId = result.ItemId });
    }

    /// <inheritdoc />
    public async Task<ServiceResponse<ActionResponse>> UpdateSchemaDefinitionAsync(UpdateSchemaDefinitionRequest request)
    {
        var validationResult = await _requestValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
            return new ServiceResponse<ActionResponse>().SetErrors(validationResult.Errors);

        var schema = await _repository.GetItemAsync<SchemaDefinition>(request.ItemId);
        if (schema == null || schema.IsSystemEntity)
            return SchemaNotFoundResponse();

        if (await IsSchemaNameExistsAsync(request.SchemaName, schema.ItemId))
            return new ServiceResponse<ActionResponse>().SetErrorMessage("Schema with the same name already exists").SetHttpStatusCode(400);

        if (IsReservedPlatformCollection(request.CollectionName, request.SchemaType, schema) || await IsSystemCollectionNameAsync(request.CollectionName, request.SchemaType))
            return new ServiceResponse<ActionResponse>().SetErrorMessage($"Collection name '{request.CollectionName}' is reserved by a system entity").SetHttpStatusCode(400);

        var collidingSchemaName = await FindCollidingSchemaNameAsync(request.SchemaName, schema.ItemId);
        if (collidingSchemaName is not null)
            return new ServiceResponse<ActionResponse>().SetErrorMessage($"Schema name '{request.SchemaName}' conflicts with the GraphQL types generated for existing schema '{collidingSchemaName}'").SetHttpStatusCode(400);

        // Resending the stored name unchanged (ordinal) skips the check, so schemas that already share a collection stay editable.
        if (!string.Equals(request.CollectionName, schema.CollectionName, StringComparison.Ordinal))
        {
            var collectionOwner = await FindCollectionNameOwnerAsync(request.CollectionName, request.SchemaType, schema.ItemId);
            if (collectionOwner is not null)
                return CollectionNameInUseResponse(request.CollectionName, collectionOwner);
        }

        var previousGeoJsonFieldNames = schema.Fields.Where(IsGeoIndexed).Select(f => f.Name).ToHashSet();
        var previousSchemaName = schema.SchemaName;
        var previousFields = schema.Fields.ToDictionary(f => f.Name, StringComparer.Ordinal);

        schema.CollectionName = request.CollectionName;
        schema.Fields = request.Fields?.Select(f => new FieldDefinition { Name = f.Name, Type = f.Type, IsArray = f.IsArray, EnumValues = f.EnumValues ?? [], IsPIIData = f.IsPIIData, IsUniqueData = f.IsUniqueData, Description = f.Description, RequiredOn = f.RequiredOn }).ToList() ?? [];
        schema.SchemaName = request.SchemaName;
        schema.SchemaType = request.SchemaType;
        schema.InjectDefaultValue();
        if (request.SchemaType == SchemaType.Entity)
            schema.AddDefaultFields();

        await _referenceHelper.AddReferenceInnerFieldsToSchemaAsync(schema);
        // Defaults aren't part of this request: keep each one whose property still has the same type and list setting.
        foreach (var field in schema.Fields)
        {
            if (previousFields.TryGetValue(field.Name, out var previous) && previous.Type == field.Type && previous.IsArray == field.IsArray)
                field.DefaultValue = previous.DefaultValue;
        }
        RenameVariablePrefix(schema, previousSchemaName);
        var result = await _repository.UpdateAsync(schema);
        await RenameReferenceTargetsAsync(previousSchemaName, schema.SchemaName);
        await RenamePolicyReferenceTargetsAsync(previousSchemaName, schema.SchemaName);
        await RenameValidationVariablePrefixAsync(schema.ItemId, previousSchemaName, schema.SchemaName);
        await _schemaChangeLogService.CreateSchemaChangeLogAsync(schema.ItemId, SchemaChangeType.SchemaUpdate);
        await _schemaChangeLogService.NotifyChangedAsync(schema, SchemaChangeType.SchemaUpdate);
        await ReconcileGeoJsonFieldIndexesAsync(schema, previousGeoJsonFieldNames);
        await _referenceHelper.ApplyChangesToReferenceEntityFields(schema);
        return new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true, ItemId = result.ItemId });
    }

    /// <inheritdoc />
    public async Task<ServiceResponse<ActionResponse>> DeleteSchemaAsync(string id)
    {
        var schema = await _repository.GetItemAsync<SchemaDefinition>(id);
        if (schema == null || schema.IsSystemEntity)
            return SchemaNotFoundResponse();

        var filter = Builders<SchemaDefinition>.Filter.Eq(x => x.ItemId, id);
        var result = await _repository.DeleteAsync(filter);
        await _schemaChangeLogService.CreateSchemaChangeLogAsync(schema.ItemId, SchemaChangeType.SchemaDelete);
        await _schemaChangeLogService.NotifyChangedAsync(schema, SchemaChangeType.SchemaDelete);
        return new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true, ItemId = result.ItemId });
    }

    /// <inheritdoc />
    public async Task<ServiceResponse<SchemaDefinitionResponse>> GetSchemaByIdAsync(string id)
    {
        var schema = await _repository.GetItemAsync<SchemaDefinition>(id);
        if (schema == null || schema.IsSystemEntity)
            return new ServiceResponse<SchemaDefinitionResponse>().SetErrorMessage("Schema not found").SetHttpStatusCode(404);

        var validations = await _repository.GetItemsAsync<DataValidation>(new BsonDocument { { nameof(DataValidation.SchemaId), schema.ItemId } }, null, null, 0, 1000);
        var allPolicies = await _repository.GetItemsAsync<DataAccessPolicy>(new BsonDocument { { nameof(DataAccessPolicy.SchemaName), schema.SchemaName } }, null, null, 0, 1000);
        // Matched by name, which a system schema of the same name shares: keep only this schema's own policies.
        var policies = allPolicies.Where(p => string.IsNullOrEmpty(p.SchemaId) || p.SchemaId == schema.ItemId).ToList();
        var response = schema.MapToResponse(policies, validations);
        await _referenceHelper.MapDtoSchemasReferencesToResponse(new List<SchemaDefinitionResponse> { response });
        await MarkLiveAsync([response]);
        return new ServiceResponse<SchemaDefinitionResponse>().SetSuccess(response);
    }

    /// <inheritdoc />
    public async Task<PaginationResponse<SchemaDefinitionResponse>> GetAllSchemasAsync(GetSchemaDefinitionListRequest request)
    {
        var filter = SchemaDefinitionFilterHelper.GetFilter(request);
        filter.Add(nameof(SchemaDefinition.IsSystemEntity), new BsonDocument("$ne", true));
        var sort = SchemaDefinitionFilterHelper.GetSorting(request.SortBy, request.SortDescending);
        var (items, total) = await _repository.GetItemsWithCountAsync<SchemaDefinition>(filter: filter, sort: sort, projection: null, skip: (request.PageNo - 1) * request.PageSize, limit: request.PageSize);
        var list = items.Select(s => s.MapToResponse()).ToList();
        await _referenceHelper.MapDtoSchemasReferencesToResponse(list);
        await MarkLiveAsync(list);
        return new PaginationResponse<SchemaDefinitionResponse>(total, list);
    }

    /// <summary>Sets <see cref="SchemaDefinitionResponse.IsLive"/>, left null when the live version is unknown.</summary>
    private async Task MarkLiveAsync(IReadOnlyCollection<SchemaDefinitionResponse> responses)
    {
        if (_liveSchemaCatalog is null || responses.Count == 0)
            return;

        var liveIds = await _liveSchemaCatalog.GetLiveSchemaIdsAsync(TenantContext.GetTenantId());
        if (liveIds is null)
            return;

        foreach (var response in responses)
            response.IsLive = liveIds.Contains(response.Id);
    }

    public const int ReferenceTargetsPerGroup = 50;
    private const int MaxReferenceTargetKeywordLength = 100;

    /// <inheritdoc />
    public async Task<ServiceResponse<ReferenceTargetsResponse>> GetReferenceTargetsAsync(string? keyword, string? schemaName = null)
    {
        // One query: the projected, non-deleted Entity schemas, matched in Mongo and capped per group by $facet.
        var match = new BsonDocument
        {
            { nameof(SchemaDefinition.IsDeleted), false },
            { nameof(SchemaDefinition.SchemaType), (int)SchemaType.Entity },
        };
        var search = keyword?.Trim();
        if (!string.IsNullOrWhiteSpace(schemaName))
            match.Add(nameof(SchemaDefinition.SchemaName), schemaName.Trim());
        else if (!string.IsNullOrEmpty(search))
        {
            // Plain text, any case: the keyword is escaped, never read as a pattern.
            var text = new BsonRegularExpression(System.Text.RegularExpressions.Regex.Escape(search[..Math.Min(search.Length, MaxReferenceTargetKeywordLength)]), "i");
            match.Add("$or", new BsonArray
            {
                new BsonDocument(nameof(SchemaDefinition.SchemaName), text),
                new BsonDocument(nameof(SchemaDefinition.Description), text),
            });
        }

        BsonArray Group(BsonDocument groupMatch) => new()
        {
            new BsonDocument("$match", groupMatch),
            new BsonDocument("$limit", ReferenceTargetsPerGroup),
        };
        // Only the system entities a lookup may see, before the limit so hidden ones take no place (SystemLookupTargets).
        var systemGroup = new BsonDocument
        {
            { nameof(SchemaDefinition.IsSystemEntity), true },
            { nameof(SchemaDefinition.SchemaName), new BsonDocument("$in", new BsonArray(SystemLookupTargets.SchemaNames)) },
        };
        var pipeline = new[]
        {
            new BsonDocument("$match", match),
            new BsonDocument("$project", new BsonDocument
            {
                { nameof(SchemaDefinition.SchemaName), 1 },
                { nameof(SchemaDefinition.Description), 1 },
                { nameof(SchemaDefinition.IsSystemEntity), 1 },
                { $"{nameof(SchemaDefinition.Fields)}.{nameof(FieldDefinition.Name)}", 1 },
                { $"{nameof(SchemaDefinition.Fields)}.{nameof(FieldDefinition.Type)}", 1 },
                { $"{nameof(SchemaDefinition.Fields)}.{nameof(FieldDefinition.IsArray)}", 1 },
                { $"{nameof(SchemaDefinition.Fields)}.{nameof(FieldDefinition.IsPIIData)}", 1 },
                { $"{nameof(SchemaDefinition.Fields)}.{nameof(FieldDefinition.IsUniqueData)}", 1 },
                { $"{nameof(SchemaDefinition.Fields)}.{nameof(FieldDefinition.IsReferenceField)}", 1 },
                { $"{nameof(SchemaDefinition.Fields)}.{nameof(FieldDefinition.EnumValues)}", 1 },
            }),
            new BsonDocument("$sort", new BsonDocument(nameof(SchemaDefinition.SchemaName), 1)),
            new BsonDocument("$facet", new BsonDocument
            {
                { "Entities", Group(new BsonDocument(nameof(SchemaDefinition.IsSystemEntity), new BsonDocument("$ne", true))) },
                { "SystemEntities", Group(systemGroup) },
            }),
        };
        var result = await _repository.AggregateOneAsync<SchemaDefinition>(pipeline);

        List<ReferenceTargetSchema> Read(string group) =>
            result?.GetValue(group, new BsonArray()).AsBsonArray.Select(item => ToReferenceTarget(item.AsBsonDocument)).ToList() ?? [];
        return new ServiceResponse<ReferenceTargetsResponse>().SetSuccess(new ReferenceTargetsResponse
        {
            Entities = Read("Entities"),
            SystemEntities = Read("SystemEntities").Select(OnlyOpenFields).ToList(),
        });
    }

    /// <summary>A system entity with only the properties a lookup may name (SystemLookupTargets).</summary>
    private static ReferenceTargetSchema OnlyOpenFields(ReferenceTargetSchema schema)
    {
        schema.Fields = schema.Fields.Where(f => SystemLookupTargets.IsOpen(schema.SchemaName, f.Name)).ToList();
        return schema;
    }

    private static ReferenceTargetSchema ToReferenceTarget(BsonDocument schema) => new()
    {
        SchemaName = schema.GetValue(nameof(SchemaDefinition.SchemaName), string.Empty).AsString,
        Description = schema.GetValue(nameof(SchemaDefinition.Description), BsonNull.Value) is BsonString { Value: var description } ? description : null,
        IsSystemEntity = schema.GetValue(nameof(SchemaDefinition.IsSystemEntity), false).ToBoolean(),
        // Reference fields (dotted paths into another schema) can't be targets.
        Fields = schema.GetValue(nameof(SchemaDefinition.Fields), new BsonArray()).AsBsonArray
            .Select(f => f.AsBsonDocument)
            .Where(f => !f.GetValue(nameof(FieldDefinition.IsReferenceField), false).ToBoolean())
            .Select(f => new ReferenceTargetField
            {
                Name = f.GetValue(nameof(FieldDefinition.Name), string.Empty).AsString,
                Type = f.GetValue(nameof(FieldDefinition.Type), string.Empty).AsString,
                IsArray = f.GetValue(nameof(FieldDefinition.IsArray), false).ToBoolean(),
                IsPIIData = f.GetValue(nameof(FieldDefinition.IsPIIData), false).ToBoolean(),
                IsUniqueData = f.GetValue(nameof(FieldDefinition.IsUniqueData), false).ToBoolean(),
                EnumValues = f.GetValue(nameof(FieldDefinition.EnumValues), BsonNull.Value) is BsonArray { Count: > 0 } values
                    ? values.Where(v => v.IsString).Select(v => v.AsString).ToList()
                    : null,
            })
            .ToList(),
    };

    /// <inheritdoc />
    public async Task<ServiceResponse<SchemaAggregationResponse>> GetSchemaAggregationAsync()
    {
        var pipeline = SchemaDefinitionFilterHelper.BuildAggregationPipeline();
        var doc = await _repository.AggregateOneAsync<SchemaDefinition>(pipeline);

        long Get(string key) => doc?.GetValue(key, 0).ToInt64() ?? 0;

        var read = new SchemaAccessLevelCounts { Public = Get("ReadPublic"), User = Get("ReadUser"), Custom = Get("ReadCustom") };
        var write = new SchemaAccessLevelCounts { Public = Get("WritePublic"), User = Get("WriteUser"), Custom = Get("WriteCustom") };
        var edit = new SchemaAccessLevelCounts { Public = Get("EditPublic"), User = Get("EditUser"), Custom = Get("EditCustom") };
        var delete = new SchemaAccessLevelCounts { Public = Get("DeletePublic"), User = Get("DeleteUser"), Custom = Get("DeleteCustom") };

        var aggregation = new SchemaAggregationResponse
        {
            Read = read,
            Write = write,
            Edit = edit,
            Delete = delete,
            TotalPublicPermission = read.Public + write.Public + edit.Public + delete.Public,
            TotalUserPermission = read.User + write.User + edit.User + delete.User,
            TotalCustomPermission = read.Custom + write.Custom + edit.Custom + delete.Custom,
        };

        return new ServiceResponse<SchemaAggregationResponse>().SetSuccess(aggregation);
    }

    /// <inheritdoc />
    public async Task<Dictionary<string, bool>> ResetSchemaStructureAsync(int pageNo = 1, int pageSize = 10)
    {
        var result = new Dictionary<string, bool>();
        var filter = new BsonDocument
        {
            { nameof(SchemaDefinition.SchemaType), SchemaType.Entity },
            { nameof(SchemaDefinition.IsSystemEntity), new BsonDocument("$ne", true) }
        };
        var schemaDefinitions = await _repository.GetItemsAsync<SchemaDefinition>(filter, null, null, 0, 1000);

        foreach (var schemaDefinition in schemaDefinitions)
        {
            _logger.LogInformation("Resetting schema: {SchemaName}", schemaDefinition.SchemaName);
            try
            {
                await _referenceHelper.AddReferenceInnerFieldsToSchemaAsync(schemaDefinition);
                await _repository.UpdateAsync(schemaDefinition);
                await _schemaChangeLogService.CreateSchemaChangeLogAsync(schemaDefinition.ItemId, SchemaChangeType.SchemaFieldUpdate);
                result.Add(schemaDefinition.SchemaName, true);
            }
            catch (Exception ex)
            {
                result.Add(schemaDefinition.SchemaName, false);
                _logger.LogError(ex, "Error resetting schema: {SchemaId} {SchemaName}", schemaDefinition.ItemId, schemaDefinition.SchemaName);
            }
        }
        return result;
    }


    public async Task<ServiceResponse<CollectionListResponse>> GetEntityCollectionsAsync()
    {
        var filter = new BsonDocument
        {
            { nameof(SchemaDefinition.SchemaType), SchemaType.Entity },
            { nameof(SchemaDefinition.IsSystemEntity), new BsonDocument("$ne", true) }
        };
        var schemas = await _repository.GetItemsAsync<SchemaDefinition>(filter, null, null, 0, 1000);

        var collections = schemas.Select(s => new CollectionSummaryResponse
        {
            Name = s.GetSchemaNameForProject(),
            CollectionName = s.CollectionName,
            Description = string.Empty,
            Type = SchemaType.Entity.ToString()
        }).ToList();

        return new ServiceResponse<CollectionListResponse>().SetSuccess(
            new CollectionListResponse { Collections = collections }
        );
    }

    public async Task<ServiceResponse<CollectionDetailResponse>> GetEntityCollectionByNameAsync(string projectSchemaName)
    {
        var filter = new BsonDocument
        {
            { nameof(SchemaDefinition.SchemaName), projectSchemaName },
            { nameof(SchemaDefinition.SchemaType), SchemaType.Entity },
            { nameof(SchemaDefinition.IsSystemEntity), new BsonDocument("$ne", true) }
        };
        var schemas = await _repository.GetItemsAsync<SchemaDefinition>(filter, null, null, 0, 1);
        var schema = schemas.FirstOrDefault();

        if (schema is null)
        {
            return new ServiceResponse<CollectionDetailResponse>()
                .SetErrorMessage("Collection not found")
                .SetHttpStatusCode(404);
        }

        var hierarchicalFields = SchemaDefinitionMapping.GetFieldDefinitionResponses(schema.Fields, [], [], "");

        return new ServiceResponse<CollectionDetailResponse>().SetSuccess(new CollectionDetailResponse
        {
            Name = schema.GetSchemaNameForProject(),
            CollectionName = schema.CollectionName,
            Description = string.Empty,
            Type = SchemaType.Entity.ToString(),
            Fields = hierarchicalFields.MapToCollectionFields()
        });
    }

    // A tenant schema must never point the gateway at a system entity's collection (Users, Roles, ...).
    // Case-insensitive, Entity schemas only (a Dto has no backing collection).
    /// <inheritdoc />
    public async Task<ServiceResponse<ActionResponse>> SetFieldDefaultAsync(SetFieldDefaultRequest request)
    {
        var schema = string.IsNullOrWhiteSpace(request.SchemaId) ? null : await _repository.GetItemAsync<SchemaDefinition>(request.SchemaId);
        if (schema is null || schema.IsSystemEntity)
            return SchemaNotFoundResponse();

        var field = schema.Fields.FirstOrDefault(f => f.Name == request.FieldName);
        if (field is null)
            return new ServiceResponse<ActionResponse>().SetErrorMessage($"Property '{request.FieldName}' was not found on {schema.SchemaName}").SetHttpStatusCode(400);

        FieldDefaultValue? defaultValue = null;
        if (request.DefaultValue is { } requested)
        {
            defaultValue = new FieldDefaultValue
            {
                Kind = requested.Kind,
                Value = JsonValueHelper.ToStorableValue(requested.Value),
                Offset = requested.Kind == DefaultValueKind.Now ? requested.Offset : null,
            };
            var problem = FieldDefaultValueCheck.Check(field.Name, field.Type, field.IsArray, field.EnumValues, defaultValue,
                schema.SchemaName, VariableSyntax.FieldsOf(schema.Fields));
            if (problem is not null)
                return new ServiceResponse<ActionResponse>().SetErrorMessage(problem).SetHttpStatusCode(400);
        }

        field.DefaultValue = defaultValue;
        await _repository.UpdateAsync(schema);
        await _schemaChangeLogService.CreateSchemaChangeLogAsync(schema.ItemId, SchemaChangeType.SchemaFieldUpdate);
        _logger.LogInformation("Default value of {SchemaName}.{FieldName} {Action}", schema.SchemaName, field.Name, defaultValue is null ? "cleared" : "set");
        return new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true, ItemId = schema.ItemId });
    }

    /// <summary>Templates name their own schema ({{Employee.FirstName}}), so a rename rewrites that prefix.</summary>
    private static void RenameVariablePrefix(SchemaDefinition schema, string previousName)
    {
        if (string.Equals(previousName, schema.SchemaName, StringComparison.Ordinal))
            return;
        foreach (var template in schema.Fields.Select(f => f.DefaultValue).OfType<FieldDefaultValue>().Where(d => d.Kind == DefaultValueKind.Template))
            template.Value = RenamePrefix(template.Value, previousName, schema.SchemaName);
    }

    /// <summary>Version-1 validation values may be a variable of their own schema; a rename rewrites the prefix.</summary>
    private async Task RenameValidationVariablePrefixAsync(string schemaId, string previousName, string newName)
    {
        if (string.Equals(previousName, newName, StringComparison.Ordinal))
            return;
        var filter = new BsonDocument { { nameof(DataValidation.SchemaId), schemaId }, { nameof(DataValidation.IsDeleted), false } };
        var validations = await _repository.GetItemsAsync<DataValidation, DataValidation>(filter);
        var changed = new List<DataValidation>();
        foreach (var validation in validations ?? [])
        {
            var touched = false;
            foreach (var rule in validation.Validations.Where(r => r.EvaluationVersion >= 1))
            {
                var value = RenamePrefix(rule.Value, previousName, newName);
                var secondary = RenamePrefix(rule.SecondaryValue, previousName, newName);
                touched |= !Equals(value, rule.Value) || !Equals(secondary, rule.SecondaryValue);
                rule.Value = value;
                rule.SecondaryValue = secondary;
            }
            if (touched)
                changed.Add(validation);
        }
        if (changed.Count > 0)
            await _repository.UpdateManyAsync(changed);
    }

    private static object? RenamePrefix(object? value, string previousName, string newName) => value switch
    {
        string text => System.Text.RegularExpressions.Regex.Replace(text, @"\{\{(\s*)" + System.Text.RegularExpressions.Regex.Escape(previousName) + @"\.", m => $"{{{{{m.Groups[1].Value}{newName}.", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1)),
        System.Collections.IEnumerable list => list.Cast<object?>().Select(item => RenamePrefix(item, previousName, newName)).ToArray(),
        _ => value,
    };

    /// <summary>
    /// Reference and Must not exist in rules name the schema they point at, so a rename carries them over; otherwise
    /// the next publish would fail because the old name no longer exists.
    /// </summary>
    private async Task RenameReferenceTargetsAsync(string previousName, string newName)
    {
        if (string.Equals(previousName, newName, StringComparison.Ordinal))
            return;

        var filter = new BsonDocument
        {
            { nameof(DataValidation.IsDeleted), false },
            { nameof(DataValidation.Validations), new BsonDocument("$elemMatch", new BsonDocument
                {
                    { nameof(ValidationRule.Type), new BsonDocument("$in", new BsonArray { nameof(ValidationType.Reference), nameof(ValidationType.NotExistsIn) }) },
                    { nameof(ValidationRule.Value), previousName },
                }) },
        };
        var validations = await _repository.GetItemsAsync<DataValidation, DataValidation>(filter);
        if (validations is null || validations.Count == 0)
            return;

        foreach (var rule in validations.SelectMany(v => v.Validations)
                     .Where(r => ReferenceTargets.IsLookupRule(r) && ReferenceTargets.TargetSchemaName(r) == previousName))
        {
            rule.Value = newName;
        }
        await _repository.UpdateManyAsync(validations);
        _logger.LogInformation("Reference validations on {Count} fields now point at {NewName} (was {PreviousName})",
            validations.Count, LogMasking.OneLine(newName), LogMasking.OneLine(previousName));
    }

    /// <summary>
    /// Access policy rules that look into a schema (EXISTS_IN / NOT_EXISTS_IN) name it in their Reference, so a rename
    /// carries them over; otherwise they would fail closed on the missing name. Works on the raw documents and sets only
    /// the exact Reference.SchemaName paths that match, so nothing else in a policy changes. Soft-deleted policies are left alone.
    /// Field renames are not rewritten here: such a rule fails closed with a warning, by design.
    /// </summary>
    private async Task RenamePolicyReferenceTargetsAsync(string previousName, string newName)
    {
        if (string.Equals(previousName, newName, StringComparison.Ordinal))
            return;

        const string collection = "DataAccessPolicys";
        var filter = new BsonDocument(nameof(DataAccessPolicy.IsDeleted), new BsonDocument("$ne", true));
        var policies = await _repository.GetItemsAsync(collection, filter, null, null, 0, 0);
        if (policies is null || policies.Count == 0)
            return;

        var schemaIds = new HashSet<string>(StringComparer.Ordinal);
        var changed = 0;
        foreach (var listed in policies)
        {
            var policy = listed;
            for (var attempt = 1; ; attempt++)
            {
                var paths = ReferencePaths(policy, previousName);
                if (paths.Count == 0)
                    break;

                // Each path must still hold the old name: a concurrent edit that reordered the rules would otherwise
                // move this name onto another rule's Reference. On a miss the policy is read again and retried.
                var id = policy[GraphQlConstant.DbEntityIdFieldName];
                var guarded = new BsonDocument(GraphQlConstant.DbEntityIdFieldName, id);
                foreach (var path in paths)
                    guarded[path] = previousName;
                var update = Builders<BsonDocument>.Update.Combine(paths.Select(path => Builders<BsonDocument>.Update.Set(path, newName)));
                if (await _repository.FindOneAndUpdateAsync(collection, guarded, update) is not null)
                {
                    changed++;
                    if (policy.TryGetValue(nameof(DataAccessPolicy.SchemaId), out var schemaId) && schemaId.IsString && !string.IsNullOrEmpty(schemaId.AsString))
                        schemaIds.Add(schemaId.AsString);
                    break;
                }
                if (attempt == MaxRenameAttempts)
                {
                    _logger.LogWarning("Policy {PolicyId} kept changing while {PreviousName} was renamed to {NewName}; its cross-schema rules were not rewritten",
                        id, LogMasking.OneLine(previousName), LogMasking.OneLine(newName));
                    break;
                }
                var current = await _repository.GetItemsAsync(collection,
                    new BsonDocument { { GraphQlConstant.DbEntityIdFieldName, id }, { nameof(DataAccessPolicy.IsDeleted), new BsonDocument("$ne", true) } }, null, null, 0, 1);
                if (current is not { Count: > 0 })
                    break;
                policy = current[0];
            }
        }

        foreach (var schemaId in schemaIds)
            await _schemaChangeLogService.CreateSchemaChangeLogAsync(schemaId, SchemaChangeType.SchemaPolicyUpdate);
        if (changed > 0)
            _logger.LogInformation("Cross-schema access rules on {Count} policies now point at {NewName} (was {PreviousName})",
                changed, LogMasking.OneLine(newName), LogMasking.OneLine(previousName));
    }

    private const int MaxRenameAttempts = 3;

    private static List<string> ReferencePaths(BsonDocument policy, string previousName)
    {
        var paths = new List<string>();
        if (policy.TryGetValue(nameof(DataAccessPolicy.RuleGroup), out var ruleGroup) && ruleGroup.IsBsonDocument)
            CollectReferencePaths(ruleGroup.AsBsonDocument, nameof(DataAccessPolicy.RuleGroup), previousName, paths);
        return paths;
    }

    /// <summary>The dotted paths of every Rules[i].Reference.SchemaName in the group (and its nested groups) equal to <paramref name="previousName"/>.</summary>
    private static void CollectReferencePaths(BsonDocument group, string path, string previousName, List<string> paths)
    {
        if (group.TryGetValue(nameof(PolicyRuleGroup.Rules), out var rules) && rules.IsBsonArray)
        {
            for (var i = 0; i < rules.AsBsonArray.Count; i++)
            {
                if (rules.AsBsonArray[i] is BsonDocument rule
                    && rule.TryGetValue(nameof(PolicyRule.Reference), out var reference) && reference.IsBsonDocument
                    && reference.AsBsonDocument.TryGetValue(nameof(PolicyReference.SchemaName), out var name)
                    && name.IsString && string.Equals(name.AsString, previousName, StringComparison.Ordinal))
                {
                    paths.Add($"{path}.{nameof(PolicyRuleGroup.Rules)}.{i}.{nameof(PolicyRule.Reference)}.{nameof(PolicyReference.SchemaName)}");
                }
            }
        }
        if (group.TryGetValue(nameof(PolicyRuleGroup.NestedGroups), out var nested) && nested.IsBsonArray)
        {
            for (var j = 0; j < nested.AsBsonArray.Count; j++)
            {
                if (nested.AsBsonArray[j] is BsonDocument child)
                    CollectReferencePaths(child, $"{path}.{nameof(PolicyRuleGroup.NestedGroups)}.{j}", previousName, paths);
            }
        }
    }

    // A platform collection (KeyValueStores and the like, see ReservedCollectionNames) is never a tenant Entity's
    // collection. An update that keeps an Entity's stored collection unchanged is not rechecked, so a schema saved
    // before a name was reserved stays editable; the gateway still never serves it (SchemaAssembler drops it).
    private static bool IsReservedPlatformCollection(string? collectionName, SchemaType schemaType, SchemaDefinition? stored = null) =>
        schemaType == SchemaType.Entity
        && ReservedCollectionNames.Contains(collectionName)
        && !(stored is { SchemaType: SchemaType.Entity } && string.Equals(stored.CollectionName, collectionName, StringComparison.Ordinal));

    private async Task<bool> IsSystemCollectionNameAsync(string? collectionName, SchemaType schemaType)
    {
        if (schemaType != SchemaType.Entity || string.IsNullOrWhiteSpace(collectionName))
            return false;

        var filter = new BsonDocument
        {
            { nameof(SchemaDefinition.IsSystemEntity), true },
            { nameof(SchemaDefinition.CollectionName), new BsonRegularExpression($"^{System.Text.RegularExpressions.Regex.Escape(collectionName.Trim())}$", "i") }
        };
        var matches = await _repository.GetItemsAsync<SchemaDefinition>(filter, null, null, 0, 1);
        return matches is { Count: > 0 };
    }

    // excludeItemId lets a rename check "is this name taken by some OTHER schema" instead of
    // treating the schema's own current name as a collision with itself.
    private async Task<bool> IsSchemaNameExistsAsync(string schemaName, string? excludeItemId = null)
    {
        // System entities (platform-owned) never count: a tenant may reuse their names.
        var filter = Builders<SchemaDefinition>.Filter.And(
            Builders<SchemaDefinition>.Filter.Eq(x => x.SchemaName, schemaName),
            Builders<SchemaDefinition>.Filter.Ne(x => x.IsSystemEntity, true));
        var schema = await _repository.GetItemAsync(filter);
        return schema != null && schema.ItemId != excludeItemId;
    }

    // GraphqlSchemaBuilder derives synthetic GraphQL type names for every schema by appending one
    // of these suffixes to its SchemaName (QueryOutputType, QueryResponseType, InsertInputType,
    // UpdateInputType, DeleteInputType, EntityFilterInputType/ChildSchemaFilterInputType, and the
    // Dto Input type). Two schemas whose derived names collide (e.g. "Foo" and "FooResult") make
    // HotChocolate throw a SchemaException at schema-build time for every request on that tenant, so
    // this has to be rejected up front, at save time, rather than discovered later at request time.
    private static readonly string[] ReservedSchemaNameSuffixes = ["", "Result", "Input", "InsertInput", "UpdateInput", "DeleteInput", "FilterInput"];

    private async Task<string?> FindCollidingSchemaNameAsync(string schemaName, string? excludeItemId)
    {
        var filter = new BsonDocument
        {
            { nameof(SchemaDefinition.IsDeleted), false },
            { nameof(SchemaDefinition.IsSystemEntity), new BsonDocument("$ne", true) }
        };
        var existingSchemas = await _repository.GetItemsAsync<SchemaDefinition>(filter, null, null, 0, 1000);
        var candidateNames = ReservedSchemaNameSuffixes.Select(suffix => schemaName + suffix).ToHashSet(StringComparer.Ordinal);

        foreach (var existing in existingSchemas)
        {
            if (existing.ItemId == excludeItemId)
                continue;

            foreach (var suffix in ReservedSchemaNameSuffixes)
            {
                if (candidateNames.Contains(existing.SchemaName + suffix))
                    return existing.SchemaName;
            }
        }

        return null;
    }

    /// <summary>
    /// The SchemaName of another tenant Entity schema (not a system entity, not soft-deleted; a missing
    /// IsDeleted counts as not deleted) whose CollectionName equals <paramref name="collectionName"/>
    /// case-insensitively after trimming, or null. With several, the first in ordinal order. One read;
    /// <paramref name="excludeItemId"/> is excluded inside the query.
    /// </summary>
    private async Task<string?> FindCollectionNameOwnerAsync(string? collectionName, SchemaType schemaType, string? excludeItemId)
    {
        if (schemaType != SchemaType.Entity || string.IsNullOrWhiteSpace(collectionName))
            return null;

        var requested = collectionName.Trim();
        var filter = new BsonDocument
        {
            { nameof(SchemaDefinition.SchemaType), (int)SchemaType.Entity },
            { nameof(SchemaDefinition.IsSystemEntity), new BsonDocument("$ne", true) },
            { nameof(SchemaDefinition.IsDeleted), new BsonDocument("$ne", true) },
            // Stored names may carry surrounding whitespace, so the anchored pattern allows it.
            { nameof(SchemaDefinition.CollectionName), new BsonRegularExpression($"^\\s*{System.Text.RegularExpressions.Regex.Escape(requested)}\\s*$", "i") }
        };
        if (excludeItemId is not null)
            filter.Add(GraphQlConstant.DbEntityIdFieldName, new BsonDocument("$ne", excludeItemId));

        var matches = await _repository.GetItemsAsync<SchemaDefinition>(filter, null, null, 0, 0);
        return (matches ?? [])
            .Where(s => s.ItemId != excludeItemId && !s.IsSystemEntity && !s.IsDeleted && s.SchemaType == SchemaType.Entity
                        && string.Equals(s.CollectionName?.Trim(), requested, StringComparison.OrdinalIgnoreCase))
            .Select(s => s.SchemaName)
            .OrderBy(name => name, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private static ServiceResponse<ActionResponse> CollectionNameInUseResponse(string? collectionName, string ownerSchemaName) =>
        new ServiceResponse<ActionResponse>().SetErrorMessage($"Collection name '{collectionName}' is already used by schema '{ownerSchemaName}'").SetHttpStatusCode(400);

    private static ServiceResponse<ActionResponse> SchemaNotFoundResponse() =>
        new ServiceResponse<ActionResponse>().SetErrorMessage("Schema not found").SetHttpStatusCode(404);
}
