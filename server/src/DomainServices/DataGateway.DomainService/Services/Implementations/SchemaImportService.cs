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
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Blocks.Genesis.DataAccess.Rules;
using DataGateway.DomainService.Schemas;
using MongoDB.Driver;
using System.Text.Json;
using Blocks.Genesis.Entities.Data;

namespace DataGateway.DomainService.Services;

public class SchemaImportService : ISchemaImportService
{
    private readonly IMessageClient _messageClient;
    private readonly IDbRepository _dbRepository;
    private readonly ILogger<SchemaImportService> _logger;
    private readonly SchemaImportValidator _schemaImportValidator;
    private readonly IOptionsMonitor<CrossSchemaAccessOptions>? _crossSchemaAccess;

    public SchemaImportService(
        IMessageClient messageClient,
        IDbRepository dbRepository,
        ILogger<SchemaImportService> logger,
        SchemaImportValidator schemaImportValidator,
        IOptionsMonitor<CrossSchemaAccessOptions>? crossSchemaAccess = null)
    {
        _messageClient = messageClient;
        _dbRepository = dbRepository;
        _logger = logger;
        _schemaImportValidator = schemaImportValidator;
        _crossSchemaAccess = crossSchemaAccess;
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
        // 1. Deserialize
        List<SchemaExportDocument> documents;
        try
        {
            documents = JsonSerializer.Deserialize<List<SchemaExportDocument>>(jsonBytes, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? [];
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to deserialize import file for fileId={importEvent.FileId}: {ex.Message}", ex);
        }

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
        var validationErrors = await _schemaImportValidator.ValidateAsync(documents, importEvent.ProjectKey);
        if (validationErrors.Count > 0)
            throw new SchemaImportValidationException(validationErrors);
        var crossSchemaErrors = await ValidateCrossSchemaRulesAsync(documents, importEvent.ProjectKey);
        if (crossSchemaErrors.Count > 0)
            throw new SchemaImportValidationException(crossSchemaErrors);

        // 3. Determine what's present in the file
        bool hasAccessPolicies = documents.Any(d =>
            (d.RowLevelPolicies != null && d.RowLevelPolicies.Count > 0) ||
            d.Fields.Any(f => f.AccessPolicies != null));

        bool hasValidationRules = documents.Any(d =>
            d.Fields.Any(f => f.ValidationRules != null));

        // 4. Bulk upsert all schemas, policies, validations, and change logs
        var importedSchemas = await BulkUpsertSchemasAsync(documents, importEvent.ProjectKey);
        var changeLogs = new List<SchemaChangeLog>();

        if (hasAccessPolicies)
            await BulkUpsertAccessPoliciesAsync(importedSchemas, changeLogs, importEvent.ProjectKey);

        if (hasValidationRules)
            await BulkUpsertValidationsAsync(importedSchemas, changeLogs, importEvent.ProjectKey);

        // Schema-level change logs
        foreach (var (_, schema, changeType) in importedSchemas)
            BuildChangeLog(schema.ItemId, changeType, changeLogs);

        await BulkInsertChangeLogsAsync(changeLogs, importEvent.ProjectKey);

        _logger.LogInformation("ProcessImportAsync: Imported {Count} schemas for fileId={FileId}", importedSchemas.Count, importEvent.FileId);
        return importedSchemas.Count;
    }

    /// <summary>
    /// The checks of cross-schema access rules (EXISTS_IN / NOT_EXISTS_IN) that need the target definitions, as the
    /// policy API runs them: the switch and each rule against its target. Targets are the file's schemas, then the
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
        var level = CrossSchemaPolicyChecks.LevelOf(_crossSchemaAccess);
        return checks
            .SelectMany(c => CrossSchemaPolicyChecks.Problems(c.Policy, assembled[c.Document], assembled, level).Select(problem => $"{c.Prefix}: {problem}"))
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
    /// Fetches all existing schemas in one query, applies in-memory updates, then bulk-upserts everything.
    /// Returns a list of (document, resolved schema entity, change type) for downstream use.
    /// </summary>
    private async Task<List<(SchemaExportDocument Doc, SchemaDefinition Schema, SchemaChangeType ChangeType)>> BulkUpsertSchemasAsync(
        List<SchemaExportDocument> documents, string tenantId)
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

        var toUpsert = new List<SchemaDefinition>();
        var result = new List<(SchemaExportDocument, SchemaDefinition, SchemaChangeType)>();

        foreach (var doc in documents)
        {
            SchemaDefinition schema;
            SchemaChangeType changeType;

            if (existingBySchemaName.TryGetValue(doc.SchemaName, out var existing))
            {
                var mapped = doc.MapToSchemaDefinition();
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
                schema = existing;
                changeType = SchemaChangeType.SchemaUpdate;
            }
            else
            {
                schema = doc.MapToSchemaDefinition();
                if (schema.SchemaType == SchemaType.Entity)
                    schema.AddDefaultFields();
                schema.InjectDefaultValue();
                changeType = SchemaChangeType.SchemaCreate;
            }

            toUpsert.Add(schema);
            result.Add((doc, schema, changeType));
        }

        await _dbRepository.UpsertManyAsync(toUpsert, tenantId);
        return result;
    }

    /// <summary>
    /// Deletes all existing policies for the affected schemas in one query,
    /// then bulk-inserts all new policies.
    /// </summary>
    private async Task BulkUpsertAccessPoliciesAsync(
        List<(SchemaExportDocument Doc, SchemaDefinition Schema, SchemaChangeType)> importedSchemas,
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

        foreach (var (doc, schema, _) in importedSchemas)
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
        List<(SchemaExportDocument Doc, SchemaDefinition Schema, SchemaChangeType)> importedSchemas,
        List<SchemaChangeLog> changeLogs, string tenantId)
    {
        var schemaIds = importedSchemas.Select(x => x.Schema.ItemId).ToList();
        var existingValidations = await _dbRepository.GetItemsAsync<DataValidation, DataValidation>(
            Builders<DataValidation>.Filter.In(v => v.SchemaId, schemaIds), databaseName: tenantId);
        var existingByKey = existingValidations.ToDictionary(v => (v.SchemaId, v.FieldName));

        var toUpdate = new List<DataValidation>();
        var toInsert = new List<DataValidation>();

        foreach (var (doc, schema, _) in importedSchemas)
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
