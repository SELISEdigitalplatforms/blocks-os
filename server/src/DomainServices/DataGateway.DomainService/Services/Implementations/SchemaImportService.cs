using Blocks.Genesis;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Mappers;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Validators;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Blocks.Genesis.DataAccess.Evaluation;
using SortDirection = DataGateway.DomainService.Models.SortDirection;
using Blocks.Genesis.DataAccess.Rules;
using DataGateway.DomainService.Schemas;
using MongoDB.Driver;
using Blocks.Genesis.Entities.Data;

namespace DataGateway.DomainService.Services;

public class SchemaImportService : ISchemaImportService
{
    private readonly IMessageClient _messageClient;
    private readonly IDbRepository _dbRepository;
    private readonly ILogger<SchemaImportService> _logger;
    private readonly SchemaImportValidator _schemaImportValidator;
    private readonly IServiceScopeFactory _scopeFactory;

    public SchemaImportService(
        IMessageClient messageClient,
        IDbRepository dbRepository,
        ILogger<SchemaImportService> logger,
        SchemaImportValidator schemaImportValidator,
        IServiceScopeFactory scopeFactory)
    {
        _messageClient = messageClient;
        _dbRepository = dbRepository;
        _logger = logger;
        _schemaImportValidator = schemaImportValidator;
        _scopeFactory = scopeFactory;
    }

    /// <inheritdoc />
    public async Task<ServiceResponse<ActionResponse>> InitiateImportAsync(ImportSchemaRequest request)
    {
        var context = BlocksContext.GetContext();
        var tenantId = context?.TenantId ?? string.Empty;
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);

        await _messageClient.SendToConsumerAsync(new ConsumerMessage<SchemaImportEvent>
        {
            ConsumerName = GraphQlConstant.DataGatewayQueueName,
            Payload = new SchemaImportEvent
            {
                FileId = request.FileId,
                ProjectKey = tenantId,
                MessageCoRelationId = request.MessageCoRelationId,
                CallerUserId = context?.UserId ?? string.Empty,
                CallerTenantId = context?.OriginalTenantId ?? string.Empty,
                CallerOrganizationId = context?.OrganizationId ?? string.Empty
            }
        });

        _logger.LogInformation("Schema import initiated: fileId={FileId}, projectKey={ProjectKey}", request.FileId, tenantId);
        return new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true, ItemId = request.FileId });
    }

    /// <inheritdoc />
    public async Task<int> ProcessImportAsync(SchemaImportEvent importEvent, byte[] jsonBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(importEvent.ProjectKey);
        var tenantId = importEvent.ProjectKey;

        // 1. Read the file: a version 2 object (checked: format, version, options, content hash) or the legacy array.
        var file = SchemaExchangeCodec.Read(jsonBytes);
        var documents = file.Schemas;
        if (!file.IsLegacy)
            DropPartsNotInOptions(documents, file.Options);

        if (documents.Count == 0)
        {
            _logger.LogWarning("ProcessImportAsync: No documents found in import file for fileId={FileId}", importEvent.FileId);
            return 0;
        }

        // Older export files did not include ReferenceFieldType. Reconstruct it from
        // the schemas in the file so synthetic nodes in nested GraphQL filters retain
        // their actual DTO type after import.
        RestoreMissingReferenceFieldTypes(documents);

        // 2. Validate documents
        var validationErrors = await _schemaImportValidator.ValidateAsync(documents, tenantId);
        if (validationErrors.Count > 0)
            throw new SchemaImportValidationException(validationErrors);
        var crossSchemaErrors = await ValidateCrossSchemaRulesAsync(documents, tenantId);
        if (crossSchemaErrors.Count > 0)
            throw new SchemaImportValidationException(crossSchemaErrors);

        // 3. Determine what to write: a version 2 file says so in its Options; a legacy file by its content.
        bool hasAccessPolicies = file.IsLegacy
            ? documents.Any(d => (d.RowLevelPolicies != null && d.RowLevelPolicies.Count > 0) || d.Fields.Any(f => f.AccessPolicies != null))
            : file.Options.HasFlag(SchemaExportOption.AccessPolicies);

        bool hasValidationRules = file.IsLegacy
            ? documents.Any(d => d.Fields.Any(f => f.ValidationRules != null))
            : file.Options.HasFlag(SchemaExportOption.ValidationRules);

        // 4. Resolve the stored schemas, then the IsUniqueData transitions from them before anything is written.
        //    Unique-index drops run before the schema upsert and creates after it (the field must exist), so a
        //    redelivery after a drop finds the flag still on and the index already gone, and only writes the schema.
        var importedSchemas = await ResolveSchemasAsync(documents, file.IsLegacy, tenantId);
        await using var indexes = new ImportIndexScope(_scopeFactory);
        var uniqueIndexPlans = file.Options.HasFlag(SchemaExportOption.Indexes)
            ? []
            : await PlanUniqueIndexesAsync(importedSchemas, indexes, tenantId);
        await DropUniqueIndexesAsync(uniqueIndexPlans, indexes, tenantId);

        await _dbRepository.UpsertManyAsync(importedSchemas.Select(x => x.Schema).ToList(), tenantId);
        var changeLogs = new List<SchemaChangeLog>();

        if (hasAccessPolicies)
            await BulkUpsertAccessPoliciesAsync(importedSchemas, changeLogs, tenantId);

        if (hasValidationRules)
            await BulkUpsertValidationsAsync(importedSchemas, changeLogs, tenantId);

        // Schema-level change logs
        foreach (var imported in importedSchemas)
            BuildChangeLog(imported.Schema.ItemId, imported.ChangeType, changeLogs);

        await BulkInsertChangeLogsAsync(changeLogs, tenantId);

        await CreateUniqueIndexesAsync(uniqueIndexPlans, indexes, tenantId);
        await EnsureGeoJsonIndexesAsync(importedSchemas, tenantId);

        _logger.LogInformation("ProcessImportAsync: Imported {Count} schemas for fileId={FileId}", importedSchemas.Count, importEvent.FileId);
        return importedSchemas.Count;
    }

    /// <summary>
    /// A version 2 file imports only the parts its Options name: the others are left out before validation, so they
    /// are neither checked nor written.
    /// </summary>
    private static void DropPartsNotInOptions(List<SchemaExportDocument> documents, SchemaExportOption options)
    {
        foreach (var doc in documents)
        {
            if (!options.HasFlag(SchemaExportOption.AccessPolicies))
                doc.RowLevelPolicies = [];
            foreach (var field in doc.Fields)
            {
                if (!options.HasFlag(SchemaExportOption.AccessPolicies))
                    field.AccessPolicies = null;
                if (!options.HasFlag(SchemaExportOption.ValidationRules))
                    field.ValidationRules = null;
            }
        }
    }

    /// <summary>
    /// The checks of cross-schema access rules (EXISTS_IN / NOT_EXISTS_IN) that need the target definitions, as the
    /// policy API runs them: each rule against its target. Targets are the file's schemas, then the
    /// project's (a tenant Entity before a system entity of the same name). Imported schemas are tenant schemas. A
    /// file without such rules reads nothing. Their shape is checked by <see cref="SchemaImportValidator"/>; a policy
    /// whose shape is wrong is reported there only.
    /// </summary>
    private async Task<List<string>> ValidateCrossSchemaRulesAsync(List<SchemaExportDocument> documents, string tenantId)
    {
        var checks = new List<(int Document, string Prefix, DataAccessPolicy Policy)>();
        for (var i = 0; i < documents.Count; i++)
        {
            var doc = documents[i];
            foreach (var rls in doc.RowLevelPolicies ?? [])
                checks.Add((i, $"Document[{i}].RowLevelPolicy[{rls.PolicyName}]", rls.MapToRlsPolicy(string.Empty, doc.SchemaName)));
            foreach (var field in doc.Fields ?? [])
                foreach (var cls in field.AccessPolicies ?? [])
                    checks.Add((i, $"Document[{i}].{field.Name}.Policy[{cls.PolicyName}]", cls.MapToClsPolicy(string.Empty, doc.SchemaName, [field.Name])));
        }
        checks.RemoveAll(c => !CrossSchemaPolicyChecks.UsesLookups(c.Policy.RuleGroup) || PolicyLookupRuleCheck.Shape(c.Policy).Count > 0);
        if (checks.Count == 0)
            return [];

        var definitions = documents.Select((doc, i) =>
        {
            var schema = doc.MapToSchemaDefinition();
            schema.ItemId = $"import-document-{i}";
            if (schema.SchemaType == SchemaType.Entity)
                schema.AddDefaultFields();
            return schema;
        }).ToList();

        var inFile = documents.Where(d => d.SchemaType == SchemaType.Entity).Select(d => d.SchemaName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = EntityViewBuilder.PolicyLookupTargetNames(checks.Select(c => c.Policy)).Where(n => !inFile.Contains(n)).ToList();
        if (missing.Count > 0)
        {
            var stored = await _dbRepository.GetItemsAsync<SchemaDefinition, SchemaDefinition>(
                Builders<SchemaDefinition>.Filter.And(
                    Builders<SchemaDefinition>.Filter.In(s => s.SchemaName, missing),
                    Builders<SchemaDefinition>.Filter.Eq(s => s.IsDeleted, false)), databaseName: tenantId);
            foreach (var group in (stored ?? []).GroupBy(s => s.SchemaName, StringComparer.Ordinal))
            {
                var tenant = group.FirstOrDefault(s => !s.IsSystemEntity);
                if (tenant is not null)
                    definitions.Add(tenant);
                if ((tenant is null || tenant.SchemaType != SchemaType.Entity)
                    && SystemLookupTargets.Restrict(group.FirstOrDefault(s => s.IsSystemEntity)) is { } system)
                    definitions.Add(system);
            }
        }

        var assembled = CrossSchemaPolicyChecks.Assemble(definitions);
        return checks
            .SelectMany(c => CrossSchemaPolicyChecks.Problems(c.Policy, assembled[c.Document], assembled).Select(problem => $"{c.Prefix}: {problem}"))
            .ToList();
    }

    private static void RestoreMissingReferenceFieldTypes(List<SchemaExportDocument> documents)
    {
        var schemasByName = documents
            .Where(document => !string.IsNullOrWhiteSpace(document.SchemaName))
            .GroupBy(document => document.SchemaName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var document in documents)
        {
            foreach (var field in document.Fields.Where(field =>
                         field.IsReferenceField && string.IsNullOrWhiteSpace(field.ReferenceFieldType)))
            {
                var pathSegments = field.Name.Split('.');
                var containingSchema = document;
                var resolved = pathSegments.Length > 1;

                // The last segment is the scalar field itself. Following every preceding
                // segment leads to the DTO that contains that scalar field.
                for (var index = 0; index < pathSegments.Length - 1; index++)
                {
                    var reference = containingSchema.Fields.FirstOrDefault(candidate =>
                        !candidate.IsReferenceField &&
                        string.Equals(candidate.Name, pathSegments[index], StringComparison.Ordinal));

                    if (reference is null ||
                        !schemasByName.TryGetValue(reference.Type, out var referencedSchema))
                    {
                        resolved = false;
                        break;
                    }

                    containingSchema = referencedSchema;
                }

                if (resolved)
                    field.ReferenceFieldType = containingSchema.SchemaName;
            }
        }
    }

    /// <summary>
    /// Fetches all existing schemas in one query and applies the file to them in memory (written later by one
    /// UpsertMany). Returns each document with its resolved schema, change type and the stored schema it updates.
    /// A legacy file carries no RequiredOn: an existing field keeps the stored one, a new field gets None.
    /// </summary>
    private async Task<List<ImportedSchema>> ResolveSchemasAsync(List<SchemaExportDocument> documents, bool isLegacy, string tenantId)
    {
        var schemaNames = documents.Select(d => d.SchemaName).ToList();
        var existingSchemas = await _dbRepository.GetItemsAsync<SchemaDefinition, SchemaDefinition>(
            Builders<SchemaDefinition>.Filter.And(
                Builders<SchemaDefinition>.Filter.In(s => s.SchemaName, schemaNames),
                Builders<SchemaDefinition>.Filter.Ne(s => s.IsSystemEntity, true)), databaseName: tenantId);
        // Grouped rather than ToDictionary: a project can already hold two stored schemas with the same name
        // (soft-deleted ones included). Such a file is rejected before anything is written.
        var groups = existingSchemas.GroupBy(s => s.SchemaName, StringComparer.OrdinalIgnoreCase).ToList();
        var duplicatedNames = groups.Where(g => g.Skip(1).Any())
            .Select(g => $"SchemaName '{g.Key}' matches more than one existing schema; resolve the duplicate before importing.")
            .ToList();
        if (duplicatedNames.Count > 0)
            throw new SchemaImportValidationException(duplicatedNames);
        var existingBySchemaName = groups.ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var result = new List<ImportedSchema>();

        foreach (var doc in documents)
        {
            SchemaDefinition schema;
            SchemaChangeType changeType;
            var mapped = doc.MapToSchemaDefinition();

            if (existingBySchemaName.TryGetValue(doc.SchemaName, out var existing))
            {
                var storedFields = existing.Fields
                    .GroupBy(f => f.Name, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => (g.First().IsUniqueData, g.First().RequiredOn), StringComparer.Ordinal);
                if (isLegacy)
                    foreach (var field in mapped.Fields)
                        field.RequiredOn = storedFields.TryGetValue(field.Name, out var stored) ? stored.RequiredOn : RequiredOn.None;

                existing.SchemaName = mapped.SchemaName;
                existing.SchemaType = mapped.SchemaType;
                existing.Description = mapped.Description;
                existing.ReadAccessLevel = mapped.ReadAccessLevel;
                existing.WriteAccessLevel = mapped.WriteAccessLevel;
                existing.EditAccessLevel = mapped.EditAccessLevel;
                existing.DeleteAccessLevel = mapped.DeleteAccessLevel;
                existing.Fields = mapped.Fields;
                if (existing.SchemaType == SchemaType.Entity)
                    existing.AddDefaultFields();
                result.Add(new ImportedSchema(doc, existing, SchemaChangeType.SchemaUpdate,
                    storedFields.ToDictionary(p => p.Key, p => p.Value.IsUniqueData, StringComparer.Ordinal)));
                continue;
            }

            schema = mapped;
            if (isLegacy)
                foreach (var field in schema.Fields)
                    field.RequiredOn = RequiredOn.None;
            if (schema.SchemaType == SchemaType.Entity)
                schema.AddDefaultFields();
            schema.InjectDefaultValue();
            changeType = SchemaChangeType.SchemaCreate;
            result.Add(new ImportedSchema(doc, schema, changeType, null));
        }

        return result;
    }

    /// <summary>
    /// The IsUniqueData rule of the field editor (SchemaDefinitionService.ReconcileUniqueFieldIndexesAsync), for a
    /// legacy file or a version 2 file without Indexes: per field of the file, only a change of the flag against the
    /// stored field (false for a new schema or field) creates or drops that field's own auto-managed index (unique,
    /// on that field alone). No other index is ever dropped. Entity schemas only. The stored indexes are read once
    /// per existing schema that has a change; a new schema has none.
    /// </summary>
    private async Task<List<UniqueIndexPlan>> PlanUniqueIndexesAsync(List<ImportedSchema> importedSchemas, ImportIndexScope indexes, string tenantId)
    {
        var plans = new List<UniqueIndexPlan>();
        foreach (var imported in importedSchemas.Where(x => x.Schema.SchemaType == SchemaType.Entity))
        {
            var changed = imported.Doc.Fields
                .Where(f => (imported.StoredUnique is not null && imported.StoredUnique.TryGetValue(f.Name, out var was) && was) != f.IsUniqueData)
                .DistinctBy(f => f.Name, StringComparer.Ordinal)
                .ToList();
            if (changed.Count == 0)
                continue;

            List<SchemaIndexResponse> stored = [];
            if (imported.StoredUnique is not null)
            {
                var read = await ReadIndexesAsync(imported.Schema, indexes, tenantId);
                if (read is null)
                    continue;
                stored = read;
            }

            foreach (var field in changed)
                plans.Add(new UniqueIndexPlan(imported.Schema, field.Name, field.IsUniqueData,
                    stored.FirstOrDefault(i => i.IsUnique && i.Fields.Count == 1 && i.Fields[0].FieldName == field.Name)));
        }

        return plans;
    }

    /// <summary>The schema's index rows, or null (logged) when they cannot be read: its unique indexes are then left as they are.</summary>
    private async Task<List<SchemaIndexResponse>?> ReadIndexesAsync(SchemaDefinition schema, ImportIndexScope indexes, string tenantId)
    {
        try
        {
            var response = await indexes.Service.GetIndexesAsync(schema.ItemId, tenantId);
            if (response.IsSuccess)
                return response.Data?.Indexes ?? [];
            _logger.LogWarning("Schema import: could not read the indexes of {SchemaName} ({Code}); its unique indexes are left as they are",
                schema.SchemaName, ErrorCode(response));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Schema import: could not read the indexes of {SchemaName}; its unique indexes are left as they are", schema.SchemaName);
        }

        return null;
    }

    private async Task DropUniqueIndexesAsync(List<UniqueIndexPlan> plans, ImportIndexScope indexes, string tenantId)
    {
        foreach (var plan in plans.Where(p => !p.IsUnique && p.AutoManagedIndex is not null))
        {
            try
            {
                var response = await indexes.Service.DeleteIndexAsync(plan.AutoManagedIndex!.ItemId, tenantId, notify: false);
                if (!response.IsSuccess)
                    LogIndexFailure("drop", plan, ErrorCode(response));
            }
            catch (Exception ex)
            {
                LogIndexFailure("drop", plan, ex.GetType().Name, ex);
            }
        }
    }

    private async Task CreateUniqueIndexesAsync(List<UniqueIndexPlan> plans, ImportIndexScope indexes, string tenantId)
    {
        foreach (var plan in plans.Where(p => p.IsUnique && p.AutoManagedIndex is null))
        {
            try
            {
                var response = await indexes.Service.CreateIndexAsync(new CreateSchemaIndexRequest
                {
                    SchemaDefinitionItemId = plan.Schema.ItemId,
                    Fields = [new IndexFieldRequest { FieldName = plan.FieldName, Direction = SortDirection.ASC }],
                    IsUnique = true
                }, tenantId, notify: false);
                if (!response.IsSuccess)
                    LogIndexFailure("create", plan, ErrorCode(response));
            }
            catch (Exception ex)
            {
                LogIndexFailure("create", plan, ex.GetType().Name, ex);
            }
        }
    }

    /// <summary>
    /// Every top-level, non-array GeoJson field of an imported Entity schema gets its 2dsphere index (idempotent by
    /// name, as the field editor creates it). Import never drops one. A failure is logged and the import goes on.
    /// </summary>
    private async Task EnsureGeoJsonIndexesAsync(List<ImportedSchema> importedSchemas, string tenantId)
    {
        foreach (var schema in importedSchemas.Select(x => x.Schema).Where(s => s.SchemaType == SchemaType.Entity))
        {
            foreach (var field in schema.Fields.Where(f => f.Type == GeoJsonValidator.TypeName && !f.IsArray && !f.Name.Contains('.')))
            {
                try
                {
                    await _dbRepository.CreateGeoIndexAsync(schema.CollectionName, field.Name, SchemaIndexService.GeoJsonIndexName(field.Name), tenantId);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Schema import: could not create the 2dsphere index of {SchemaName}.{FieldName}", schema.SchemaName, field.Name);
                }
            }
        }
    }

    private void LogIndexFailure(string action, UniqueIndexPlan plan, string code, Exception? exception = null) =>
        _logger.LogWarning(exception, "Schema import: unique index {Action} for {SchemaName}.{FieldName} failed ({Code}); the import goes on",
            action, plan.Schema.SchemaName, plan.FieldName, code);

    private static string ErrorCode<T>(ServiceResponse<T> response) =>
        response.Message ?? response.Errors?.FirstOrDefault()?.ErrorMessage ?? response.HttpStatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A document of the file with the schema it resolves to and the stored IsUniqueData per field (null for a new schema).</summary>
    private sealed record ImportedSchema(SchemaExportDocument Doc, SchemaDefinition Schema, SchemaChangeType ChangeType, Dictionary<string, bool>? StoredUnique);

    /// <summary>A field whose IsUniqueData changed: the flag it gets and its auto-managed index found before the upsert.</summary>
    private sealed record UniqueIndexPlan(SchemaDefinition Schema, string FieldName, bool IsUnique, SchemaIndexResponse? AutoManagedIndex);

    /// <summary>The import's own DI scope for the scoped index service, created only when an index call is needed.</summary>
    private sealed class ImportIndexScope(IServiceScopeFactory scopeFactory) : IAsyncDisposable
    {
        private AsyncServiceScope? _scope;

        public ISchemaIndexService Service =>
            (_scope ??= scopeFactory.CreateAsyncScope()).ServiceProvider.GetRequiredService<ISchemaIndexService>();

        public ValueTask DisposeAsync() => _scope?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    /// <summary>
    /// Deletes all existing policies for the affected schemas in one query,
    /// then bulk-inserts all new policies.
    /// </summary>
    private async Task BulkUpsertAccessPoliciesAsync(
        List<ImportedSchema> importedSchemas,
        List<SchemaChangeLog> changeLogs, string tenantId)
    {
        var schemaNames = importedSchemas.Select(x => x.Schema.SchemaName).ToList();
        // Matched by name, so a system schema of the same name keeps its policies: delete only
        // policies of an imported schema (or with no schema id at all).
        var importedIds = importedSchemas.Select(x => x.Schema.ItemId).ToList();
        await _dbRepository.DeleteManyAsync(
            Builders<DataAccessPolicy>.Filter.And(
                Builders<DataAccessPolicy>.Filter.In(p => p.SchemaName, schemaNames),
                Builders<DataAccessPolicy>.Filter.Or(
                    Builders<DataAccessPolicy>.Filter.In(p => p.SchemaId, importedIds),
                    Builders<DataAccessPolicy>.Filter.Eq(p => p.SchemaId, null),
                    Builders<DataAccessPolicy>.Filter.Eq(p => p.SchemaId, ""))), tenantId);

        var toInsert = new List<DataAccessPolicy>();

        foreach (var (doc, schema, _, _) in importedSchemas)
        {
            foreach (var rls in doc.RowLevelPolicies ?? [])
            {
                var policy = rls.MapToRlsPolicy(schema.ItemId, schema.SchemaName);
                policy.InjectDefaultValue();
                toInsert.Add(policy);
                BuildChangeLog(schema.ItemId, SchemaChangeType.SchemaPolicyCreate, changeLogs);
            }

            foreach (var policy in doc.MapToClsPolicies(schema.ItemId, schema.SchemaName))
            {
                policy.InjectDefaultValue();
                toInsert.Add(policy);
                BuildChangeLog(schema.ItemId, SchemaChangeType.SchemaPolicyCreate, changeLogs);
            }
        }

        if (toInsert.Count > 0)
            await _dbRepository.InsertManyAsync(toInsert, tenantId);
    }

    /// <summary>
    /// Fetches all existing validations for the affected schemas in one query,
    /// then bulk-updates existing and bulk-inserts new ones.
    /// </summary>
    private async Task BulkUpsertValidationsAsync(
        List<ImportedSchema> importedSchemas,
        List<SchemaChangeLog> changeLogs, string tenantId)
    {
        var schemaIds = importedSchemas.Select(x => x.Schema.ItemId).ToList();
        var existingValidations = await _dbRepository.GetItemsAsync<DataValidation, DataValidation>(
            Builders<DataValidation>.Filter.In(v => v.SchemaId, schemaIds), databaseName: tenantId);
        var existingByKey = existingValidations.ToDictionary(v => (v.SchemaId, v.FieldName));

        var toUpdate = new List<DataValidation>();
        var toInsert = new List<DataValidation>();

        foreach (var (doc, schema, _, _) in importedSchemas)
        {
            foreach (var field in doc.Fields.Where(f => f.ValidationRules != null))
            {
                var rules = field.ValidationRules!.Select(r => r.MapToValidationRule()).ToList();
                var key = (schema.ItemId, field.Name);

                if (existingByKey.TryGetValue(key, out var existing))
                {
                    existing.Validations = rules;
                    toUpdate.Add(existing);
                    BuildChangeLog(schema.ItemId, SchemaChangeType.SchemaFieldValidationUpdate, changeLogs);
                }
                else
                {
                    var validation = new DataValidation { SchemaId = schema.ItemId, FieldName = field.Name, Validations = rules };
                    validation.InjectDefaultValue();
                    toInsert.Add(validation);
                    BuildChangeLog(schema.ItemId, SchemaChangeType.SchemaFieldValidationCreate, changeLogs);
                }
            }
        }

        if (toUpdate.Count > 0)
            await _dbRepository.UpdateManyAsync(toUpdate, tenantId);

        if (toInsert.Count > 0)
            await _dbRepository.InsertManyAsync(toInsert, tenantId);
    }

    private async Task BulkInsertChangeLogsAsync(List<SchemaChangeLog> changeLogs, string tenantId)
    {
        if (changeLogs.Count == 0) return;
        try
        {
            await _dbRepository.InsertManyAsync(changeLogs, tenantId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to insert {Count} schema change logs", changeLogs.Count);
        }
    }

    private static void BuildChangeLog(string schemaId, SchemaChangeType changeType, List<SchemaChangeLog> changeLogs)
    {
        var log = new SchemaChangeLog { SchemaId = schemaId, ChangeType = changeType, DoesServerAdaptChanges = false };
        log.InjectDefaultValue();
        changeLogs.Add(log);
    }
}
