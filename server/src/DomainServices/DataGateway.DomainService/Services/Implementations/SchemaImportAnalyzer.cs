using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Mappers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Models.Import;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Schemas;
using DataGateway.DomainService.Validators;
using Microsoft.Extensions.Configuration;
using MongoDB.Driver;

namespace DataGateway.DomainService.Services;

/// <summary>
/// The one analysis of an import file against the project, used by the preview, the apply check and the job, so the
/// apply does exactly what the review showed. Per schema of the file it compares the state the import would store
/// (incoming) with the project's (current), per part: schema, policies, validations, indexes. Reads are bounded: one
/// query each for the stored schemas, their policies, validations and index definitions, plus the validator's and the
/// cross-schema check's own reads. Only the preview runs the unique-index duplicate checks.
/// </summary>
public class SchemaImportAnalyzer
{
    /// <summary>The overall time budget (seconds) of one preview's duplicate checks; missing or not positive means 20.</summary>
    public const string DuplicateCheckBudgetKey = "DataGateway:SchemaImport:PreviewDuplicateCheckBudgetSeconds";

    public const int DefaultDuplicateCheckBudgetSeconds = 20;

    /// <summary>The server-side limit of one duplicate check.</summary>
    public static readonly TimeSpan DuplicateCheckMaxTime = TimeSpan.FromSeconds(5);

    private static readonly JsonSerializerOptions _nodeOptions = new();

    private readonly IDbRepository _dbRepository;
    private readonly SchemaImportValidator _validator;
    private readonly ISchemaImportDuplicateChecker _duplicateChecker;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _duplicateCheckBudget;

    public SchemaImportAnalyzer(
        IDbRepository dbRepository,
        SchemaImportValidator validator,
        ISchemaImportDuplicateChecker? duplicateChecker = null,
        IConfiguration? configuration = null,
        TimeProvider? timeProvider = null)
    {
        _dbRepository = dbRepository;
        _validator = validator;
        _duplicateChecker = duplicateChecker ?? new SchemaImportDuplicateChecker(dbRepository);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _duplicateCheckBudget = TimeSpan.FromSeconds(DuplicateCheckBudgetSeconds(configuration));
    }

    /// <summary>The configured budget in seconds: missing or not positive gives the default.</summary>
    public static int DuplicateCheckBudgetSeconds(IConfiguration? configuration) =>
        configuration?.GetValue<int?>(DuplicateCheckBudgetKey) is int seconds && seconds > 0 ? seconds : DefaultDuplicateCheckBudgetSeconds;

    /// <summary>
    /// Parts a version 2 file does not carry are left out, and reference field types missing in older files are
    /// restored from the file's own schemas, before anything is checked: the same preparation as the import.
    /// </summary>
    public static void Prepare(SchemaExportFile file)
    {
        if (!file.IsLegacy)
            SchemaImportService.DropPartsNotInOptions(file.Schemas, file.Options);
        SchemaImportService.RestoreMissingReferenceFieldTypes(file.Schemas);
    }

    /// <summary>
    /// Whether the file has a null where a document, field, policy, rule or index is expected. Such a file is not one
    /// an export writes; the review refuses it as a whole (400) instead of failing on it.
    /// </summary>
    public static bool HasNullEntries(SchemaExportFile file) =>
        file.Schemas.Any(doc => doc is null
            || doc.RowLevelPolicies?.Any(p => p is null) == true
            || doc.Indexes?.Any(i => i is null || i.Fields?.Any(f => f is null) == true) == true
            || doc.Fields?.Any(f => f is null
                || f.AccessPolicies?.Any(p => p is null) == true
                || f.ValidationRules?.Any(r => r is null) == true) == true);

    /// <summary>Analyses a prepared file (<see cref="Prepare"/>). <paramref name="runDuplicateChecks"/> is true for the preview only.</summary>
    public async Task<SchemaImportAnalysis> AnalyzeAsync(SchemaExportFile file, string tenantId, bool runDuplicateChecks, CancellationToken cancellationToken = default)
    {
        var documents = file.Schemas;
        var analysis = new SchemaImportAnalysis
        {
            File = file,
            PoliciesInScope = file.IsLegacy
                ? documents.Any(d => (d.RowLevelPolicies?.Count ?? 0) > 0 || (d.Fields ?? []).Any(f => f.AccessPolicies != null))
                : file.Options.HasFlag(SchemaExportOption.AccessPolicies),
            ValidationsInScope = file.IsLegacy
                ? documents.Any(d => (d.Fields ?? []).Any(f => f.ValidationRules != null))
                : file.Options.HasFlag(SchemaExportOption.ValidationRules),
            IndexesInScope = !file.IsLegacy && file.Options.HasFlag(SchemaExportOption.Indexes),
        };
        if (documents.Count == 0)
            return analysis;

        var rows = documents.Select((doc, i) => new SchemaImportAnalysisRow { Index = i, Document = doc, SchemaName = doc.SchemaName ?? string.Empty }).ToList();
        analysis.Rows.AddRange(rows);

        await BlockInvalidRowsAsync(rows, documents, tenantId);
        var stored = await ReadStoredSchemasAsync(rows, tenantId);
        var storedIds = stored.Values.Select(s => s.ItemId).ToList();
        var policies = analysis.PoliciesInScope ? await ReadPoliciesAsync(rows, stored, tenantId) : [];
        var validations = analysis.ValidationsInScope && storedIds.Count > 0
            ? await _dbRepository.GetItemsAsync<DataValidation, DataValidation>(Builders<DataValidation>.Filter.In(v => v.SchemaId, storedIds), databaseName: tenantId) ?? []
            : [];
        var entityIds = stored.Values.Where(s => s.SchemaType == SchemaType.Entity).Select(s => s.ItemId).ToList();
        var indexes = entityIds.Count > 0
            ? await _dbRepository.GetItemsAsync<SchemaIndexDefinition, SchemaIndexDefinition>(
                Builders<SchemaIndexDefinition>.Filter.In(i => i.SchemaDefinitionItemId, entityIds), databaseName: tenantId) ?? []
            : [];

        foreach (var row in rows.Where(r => !r.IsBlocked))
        {
            stored.TryGetValue(row.Index, out var storedSchema);
            AnalyzeRow(analysis, row, storedSchema, policies, validations, indexes);
        }

        ResolveRequires(rows);
        foreach (var row in rows.Where(r => !r.IsBlocked))
            row.Status = row.Stored is null ? SchemaImportStatus.New : row.HasChanges ? SchemaImportStatus.Changed : SchemaImportStatus.Same;

        if (runDuplicateChecks)
            await RunDuplicateChecksAsync(rows, tenantId, cancellationToken);
        return analysis;
    }

    /// <summary>
    /// The validator and cross-schema rule errors of these documents alone, by document: the apply check runs them on
    /// the selected documents, so references and lookup targets of unselected file schemas resolve to the project.
    /// </summary>
    public async Task<List<List<string>>> ValidateDocumentsAsync(List<SchemaExportDocument> documents, string tenantId)
    {
        var errors = await _validator.ValidateByDocumentAsync(documents, tenantId);
        var crossSchema = await SchemaImportCrossSchemaCheck.ValidateAsync(_dbRepository, documents, tenantId);
        for (var i = 0; i < errors.Count; i++)
            errors[i].AddRange(crossSchema[i]);
        return errors;
    }

    /// <summary>Validator and cross-schema errors block only their own row; a schema name used twice blocks every row with it.</summary>
    private async Task BlockInvalidRowsAsync(List<SchemaImportAnalysisRow> rows, List<SchemaExportDocument> documents, string tenantId)
    {
        var errors = await _validator.ValidateByDocumentAsync(documents, tenantId);
        var crossSchema = await SchemaImportCrossSchemaCheck.ValidateAsync(_dbRepository, documents, tenantId);
        var duplicated = rows.GroupBy(r => r.SchemaName, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Key.Length > 0 && g.Skip(1).Any())
            .SelectMany(g => g)
            .ToHashSet();

        foreach (var row in rows)
        {
            var messages = errors[row.Index].Concat(crossSchema[row.Index]).ToList();
            var codes = messages.Select(SchemaImportValidator.ReasonCodeOf).ToHashSet();
            if (duplicated.Contains(row))
            {
                codes.Add(SchemaImportReasonCode.DuplicateInFile);
                var message = $"Document[{row.Index}]: SchemaName '{row.SchemaName}' is used by more than one document in this import file. Schema names must be unique.";
                if (!messages.Contains(message))
                    messages.Add(message);
            }

            if (messages.Count > 0)
                Block(row, FirstCode(codes), messages);
        }
    }

    private static readonly string[] _reasonPriority =
    [
        SchemaImportReasonCode.AmbiguousMatch,
        SchemaImportReasonCode.DuplicateInFile,
        SchemaImportReasonCode.ReservedCollectionName,
        SchemaImportReasonCode.CollectionNameConflict,
        SchemaImportReasonCode.Invalid,
    ];

    private static string FirstCode(HashSet<string> codes) => _reasonPriority.First(codes.Contains);

    private static void Block(SchemaImportAnalysisRow row, string code, IEnumerable<string> reasons)
    {
        row.Status = SchemaImportStatus.Blocked;
        row.ReasonCode = code;
        row.Reasons.AddRange(reasons);
    }

    /// <summary>
    /// One read for the stored non-system schemas named like the file's (soft-deleted included, as the import's upsert
    /// matches them). A name matching more than one blocks that row as <c>ambiguousMatch</c>. Keyed by row index.
    /// </summary>
    private async Task<Dictionary<int, SchemaDefinition>> ReadStoredSchemasAsync(List<SchemaImportAnalysisRow> rows, string tenantId)
    {
        var names = rows.Select(r => r.SchemaName).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        var stored = names.Count == 0
            ? []
            : await _dbRepository.GetItemsAsync<SchemaDefinition, SchemaDefinition>(
                Builders<SchemaDefinition>.Filter.And(
                    Builders<SchemaDefinition>.Filter.In(s => s.SchemaName, names),
                    Builders<SchemaDefinition>.Filter.Ne(s => s.IsSystemEntity, true)), databaseName: tenantId) ?? [];
        var groups = stored.GroupBy(s => s.SchemaName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var result = new Dictionary<int, SchemaDefinition>();
        foreach (var row in rows)
        {
            if (!groups.TryGetValue(row.SchemaName, out var matches))
                continue;
            if (matches.Count > 1)
            {
                // Replaces any other reason: the row cannot be compared at all.
                row.Reasons.Clear();
                Block(row, SchemaImportReasonCode.AmbiguousMatch,
                    [$"Document[{row.Index}]: SchemaName '{row.SchemaName}' matches more than one existing schema; resolve the duplicate before importing."]);
                continue;
            }

            result[row.Index] = matches[0];
        }

        return result;
    }

    /// <summary>One read: policies named for the file's schemas, of a stored schema or with no schema id (as the import's delete matches them).</summary>
    private async Task<List<DataAccessPolicy>> ReadPoliciesAsync(List<SchemaImportAnalysisRow> rows, Dictionary<int, SchemaDefinition> stored, string tenantId)
    {
        var names = rows.Where(r => !r.IsBlocked).Select(r => r.SchemaName).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0)
            return [];
        var ids = stored.Values.Select(s => s.ItemId).ToList();
        return await _dbRepository.GetItemsAsync<DataAccessPolicy, DataAccessPolicy>(
            Builders<DataAccessPolicy>.Filter.And(
                Builders<DataAccessPolicy>.Filter.In(p => p.SchemaName, names),
                Builders<DataAccessPolicy>.Filter.Or(
                    Builders<DataAccessPolicy>.Filter.In(p => p.SchemaId, ids),
                    Builders<DataAccessPolicy>.Filter.Eq(p => p.SchemaId, null),
                    Builders<DataAccessPolicy>.Filter.Eq(p => p.SchemaId, ""))), databaseName: tenantId) ?? [];
    }

    private static void AnalyzeRow(SchemaImportAnalysis analysis, SchemaImportAnalysisRow row, SchemaDefinition? stored,
        List<DataAccessPolicy> policies, List<DataValidation> validations, List<SchemaIndexDefinition> indexes)
    {
        var isLegacy = analysis.File.IsLegacy;
        var doc = row.Document;
        row.Stored = stored;

        // Current state first: building the incoming schema reuses the stored object, as the import's upsert does.
        var currentSchemaNode = SchemaNode(stored, isLegacy);
        var storedUnique = stored?.Fields.GroupBy(f => f.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().IsUniqueData, StringComparer.Ordinal);
        row.Incoming = BuildIncomingSchema(doc, stored, isLegacy);
        row.ChangeType = stored is null ? SchemaChangeType.SchemaCreate : SchemaChangeType.SchemaUpdate;
        var incomingSchemaNode = SchemaNode(row.Incoming, isLegacy);
        var schemaId = row.Incoming.ItemId;

        row.Current.Schema = Hash(currentSchemaNode);
        row.IncomingParts.Schema = Hash(incomingSchemaNode);
        row.CurrentCompared.Schema = currentSchemaNode;
        row.IncomingCompared.Schema = incomingSchemaNode;
        if (row.Current.Schema != row.IncomingParts.Schema)
            row.Changes.AddRange(SchemaChanges(currentSchemaNode!, incomingSchemaNode!, stored is null));

        if (analysis.PoliciesInScope)
        {
            row.CurrentPolicies = policies
                .Where(p => p.SchemaName == row.SchemaName && (stored is not null && p.SchemaId == stored.ItemId || string.IsNullOrEmpty(p.SchemaId)))
                .ToList();
            row.IncomingPolicies = IncomingPolicies(doc, schemaId, row.Incoming.SchemaName);
            var current = row.CurrentPolicies.Select(PolicyItem).ToList();
            var incoming = row.IncomingPolicies.Select(PolicyItem).ToList();
            row.Current.Policies = HashItems(current);
            row.IncomingParts.Policies = HashItems(incoming);
            row.CurrentCompared.Policies = current;
            row.IncomingCompared.Policies = incoming;
            row.PolicyDiff = Match(current, incoming);
            if (row.Current.Policies != row.IncomingParts.Policies)
                row.Changes.AddRange(WholeItemChanges(row.PolicyDiff, "policy:", p => $"Policy {p.PolicyName} ({p.Operation})"));
        }

        if (analysis.ValidationsInScope)
        {
            row.IncomingValidations = IncomingValidations(doc, isLegacy);
            row.CurrentValidations = stored is null
                ? []
                : validations.Where(v => v.SchemaId == stored.ItemId && (!isLegacy || row.IncomingValidations.ContainsKey(v.FieldName))).ToList();
            var current = row.CurrentValidations.SelectMany(v => (v.Validations ?? []).Select(r => RuleItem(v.FieldName, r))).ToList();
            var incoming = row.IncomingValidations.SelectMany(p => p.Value.Select(r => RuleItem(p.Key, r))).ToList();
            row.Current.Validations = HashItems(current);
            row.IncomingParts.Validations = HashItems(incoming);
            row.CurrentCompared.Validations = current;
            row.IncomingCompared.Validations = incoming;
            if (row.Current.Validations != row.IncomingParts.Validations)
                row.Changes.AddRange(PropertyChanges(Match(current, incoming), "validation:", r => $"Validation {r.Field} {r.Rule.Type}"));
        }

        row.CurrentIndexes = stored is null
            ? []
            : indexes.Where(i => i.SchemaDefinitionItemId == stored.ItemId && IsListedIndex(i)).ToList();
        if (analysis.IndexesInScope)
        {
            var current = row.CurrentIndexes.Select(i => IndexItem(i.Name, i.IsUnique, i.Fields.Select(f => (f.FieldName, f.Direction < 0 ? -1 : 1)), i)).ToList();
            var incoming = (doc.Indexes ?? []).Select(i => IndexItem(i.Name, i.IsUnique, (i.Fields ?? []).Select(f => (f.FieldName, f.Direction < 0 ? -1 : 1)), (object)i)).ToList();
            row.Current.Indexes = HashItems(current);
            row.IncomingParts.Indexes = HashItems(incoming);
            row.CurrentCompared.Indexes = current;
            row.IncomingCompared.Indexes = incoming;
            var diff = Match(current, incoming);
            row.IndexesToDrop = diff.Removed.Select(i => (SchemaIndexDefinition)i.Value).ToList();
            row.IndexesToCreate = diff.Added.Select(i => (ExportIndexDefinition)i.Value).ToList();
            if (row.Current.Indexes != row.IncomingParts.Indexes)
            {
                // Indexes are only added or removed (D12): a changed key is a different index.
                row.Changes.AddRange(diff.Removed.Concat(diff.Changed.Select(c => c.Mine)).Select(i => IndexChange(i, SchemaImportChangeKind.Removed)));
                row.Changes.AddRange(diff.Added.Concat(diff.Changed.Select(c => c.Incoming)).Select(i => IndexChange(i, SchemaImportChangeKind.Added)));
            }
        }
        else if (row.Incoming.SchemaType == SchemaType.Entity)
        {
            PlanUniqueIndexOps(row, storedUnique);
        }
    }

    /// <summary>What the import stores for the document: the stored schema with the file's values (legacy keeps the stored RequiredOn), or a new one.</summary>
    private static SchemaDefinition BuildIncomingSchema(SchemaExportDocument doc, SchemaDefinition? stored, bool isLegacy)
    {
        var mapped = doc.MapToSchemaDefinition();
        if (stored is null)
        {
            if (isLegacy)
                foreach (var field in mapped.Fields)
                    field.RequiredOn = RequiredOn.None;
            if (mapped.SchemaType == SchemaType.Entity)
                mapped.AddDefaultFields();
            mapped.InjectDefaultValue();
            return mapped;
        }

        if (isLegacy)
        {
            var storedRequired = stored.Fields.GroupBy(f => f.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().RequiredOn, StringComparer.Ordinal);
            foreach (var field in mapped.Fields)
                field.RequiredOn = storedRequired.TryGetValue(field.Name, out var required) ? required : RequiredOn.None;
        }

        stored.SchemaName = mapped.SchemaName;
        stored.SchemaType = mapped.SchemaType;
        stored.Description = mapped.Description;
        stored.ReadAccessLevel = mapped.ReadAccessLevel;
        stored.WriteAccessLevel = mapped.WriteAccessLevel;
        stored.EditAccessLevel = mapped.EditAccessLevel;
        stored.DeleteAccessLevel = mapped.DeleteAccessLevel;
        stored.Fields = mapped.Fields;
        if (stored.SchemaType == SchemaType.Entity)
            stored.AddDefaultFields();
        return stored;
    }

    private static List<DataAccessPolicy> IncomingPolicies(SchemaExportDocument doc, string schemaId, string schemaName)
    {
        var result = (doc.RowLevelPolicies ?? []).Select(rls => rls.MapToRlsPolicy(schemaId, schemaName)).ToList();
        result.AddRange(doc.MapToClsPolicies(schemaId, schemaName));
        return result;
    }

    /// <summary>The rules per field the import writes: legacy only fields that carry rules, version 2 every field of the file.</summary>
    private static Dictionary<string, List<ValidationRule>> IncomingValidations(SchemaExportDocument doc, bool isLegacy)
    {
        var result = new Dictionary<string, List<ValidationRule>>(StringComparer.Ordinal);
        foreach (var field in doc.Fields ?? [])
        {
            if (isLegacy && field.ValidationRules is null)
                continue;
            var rules = (field.ValidationRules ?? []).Select(r => r.MapToValidationRule());
            if (result.TryGetValue(field.Name, out var existing))
                existing.AddRange(rules);
            else
                result[field.Name] = rules.ToList();
        }

        return result;
    }

    /// <summary>Index rows the review lists: never one on <c>_id</c> nor a 2dsphere one.</summary>
    private static bool IsListedIndex(SchemaIndexDefinition index) =>
        index.Fields is { Count: > 0 }
        && index.Fields.All(f => f.FieldName != "_id")
        && !index.Name.EndsWith("_2dsphere", StringComparison.Ordinal);

    /// <summary>
    /// The IsUniqueData rule without index sync (legacy, or version 2 without Indexes): per field, off→on with no
    /// auto-managed index plans a create, on→off with one plans its drop. Nothing else is listed or dropped.
    /// </summary>
    private static void PlanUniqueIndexOps(SchemaImportAnalysisRow row, Dictionary<string, bool>? storedUnique)
    {
        foreach (var field in (row.Document.Fields ?? []).DistinctBy(f => f.Name, StringComparer.Ordinal))
        {
            var was = storedUnique is not null && storedUnique.TryGetValue(field.Name, out var flag) && flag;
            if (was == field.IsUniqueData)
                continue;

            var auto = AutoManagedIndex(row.CurrentIndexes, field.Name);
            if (field.IsUniqueData && auto is null)
            {
                var name = SchemaIndexService.BuildIndexName([(field.Name, 1)]);
                row.UniqueIndexOps.Add(new UniqueIndexOp { FieldName = field.Name, Op = UniqueIndexOp.Create, IndexName = name });
                row.Changes.Add(new SchemaImportChange
                {
                    Field = $"index:{name}", Label = $"Index {name}", Kind = SchemaImportChangeKind.Added,
                    Incoming = IndexText(name, true, [(field.Name, 1)]),
                });
            }
            else if (!field.IsUniqueData && auto is not null)
            {
                row.UniqueIndexOps.Add(new UniqueIndexOp { FieldName = field.Name, Op = UniqueIndexOp.Drop, IndexName = auto.Name });
                row.Changes.Add(new SchemaImportChange
                {
                    Field = $"index:{auto.Name}", Label = $"Index {auto.Name}", Kind = SchemaImportChangeKind.Removed,
                    Mine = IndexText(auto.Name, true, auto.Fields.Select(f => (f.FieldName, f.Direction < 0 ? -1 : 1))),
                });
            }
        }
    }

    /// <summary>A field's own auto-managed index: unique, on that field alone.</summary>
    public static SchemaIndexDefinition? AutoManagedIndex(IEnumerable<SchemaIndexDefinition> indexes, string fieldName) =>
        indexes.FirstOrDefault(i => i.IsUnique && i.Fields.Count == 1 && i.Fields[0].FieldName == fieldName);

    /// <summary>
    /// Schema A requires schema B of the file when a field of A has type B, a Reference/NotExistsIn rule of A targets
    /// B, or a policy lookup of A targets B. A row whose required schema is blocked is blocked too (transitively).
    /// </summary>
    private static void ResolveRequires(List<SchemaImportAnalysisRow> rows)
    {
        var byName = rows.Where(r => r.SchemaName.Length > 0)
            .GroupBy(r => r.SchemaName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            List<string> targets;
            try
            {
                targets = RequiredNames(row);
            }
            catch (Exception) when (row.IsBlocked)
            {
                // A document the validator refused may be too malformed to read its references; it is blocked anyway.
                targets = [];
            }

            var required = targets
                .Where(t => !string.IsNullOrWhiteSpace(t) && byName.ContainsKey(t))
                .Select(t => byName[t])
                .Where(r => !string.Equals(r.SchemaName, row.SchemaName, StringComparison.OrdinalIgnoreCase))
                .Distinct()
                .OrderBy(r => r.Index)
                .ToList();
            row.RequiredRows = required;
            row.Requires = required.Select(r => r.SchemaName).ToList();
        }

        bool changed;
        do
        {
            changed = false;
            foreach (var row in rows.Where(r => !r.IsBlocked))
            {
                var blocked = row.RequiredRows.FirstOrDefault(r => r.IsBlocked);
                if (blocked is null)
                    continue;
                Block(row, SchemaImportReasonCode.DependencyBlocked, [$"Document[{row.Index}]: requires '{blocked.SchemaName}', which cannot be imported."]);
                changed = true;
            }
        } while (changed);
    }

    /// <summary>The names a document refers to: field types, Reference/NotExistsIn targets and policy lookup targets.</summary>
    private static List<string> RequiredNames(SchemaImportAnalysisRow row)
    {
        var doc = row.Document;
        var targets = new List<string>();
        targets.AddRange((doc.Fields ?? []).Select(f => f.Type));
        targets.AddRange((doc.Fields ?? []).SelectMany(f => f.ValidationRules ?? [])
            .Where(r => r.Type is ValidationType.Reference or ValidationType.NotExistsIn)
            .Select(r => ReferenceTargets.TargetSchemaName(new ValidationRule { Value = r.Value })));
        if (doc.Fields is not null)
            targets.AddRange(EntityViewBuilder.PolicyLookupTargetNames(IncomingPolicies(doc, string.Empty, row.SchemaName)));
        return targets;
    }

    /// <summary>
    /// The preview's duplicate checks, for every unique index listed as added. Each check is limited to 5 s and all of
    /// them together to the configured budget, measured from the first check; once it is spent the remaining checks
    /// return <c>couldNotCheck</c> without a query.
    /// </summary>
    private async Task RunDuplicateChecksAsync(List<SchemaImportAnalysisRow> rows, string tenantId, CancellationToken cancellationToken)
    {
        long? start = null;
        foreach (var row in rows.Where(r => !r.IsBlocked && r.Incoming.SchemaType == SchemaType.Entity))
        {
            var added = row.IndexesToCreate.Where(i => i.IsUnique).Select(i => (i.Name, Fields: (i.Fields ?? []).Select(f => f.FieldName).ToList()))
                .Concat(row.UniqueIndexOps.Where(o => o.Op == UniqueIndexOp.Create).Select(o => (Name: o.IndexName, Fields: new List<string> { o.FieldName })))
                .ToList();
            foreach (var (name, fields) in added)
            {
                start ??= _timeProvider.GetTimestamp();
                var remaining = _duplicateCheckBudget - _timeProvider.GetElapsedTime(start.Value);
                var outcome = remaining <= TimeSpan.Zero
                    ? DuplicateCheckOutcome.CouldNotCheck
                    : await _duplicateChecker.CheckAsync(row.Incoming.CollectionName, fields,
                        remaining < DuplicateCheckMaxTime ? remaining : DuplicateCheckMaxTime, tenantId, cancellationToken);
                if (outcome != DuplicateCheckOutcome.NoDuplicates)
                    row.Warnings.Add(new SchemaImportWarning
                    {
                        Index = name,
                        Code = outcome == DuplicateCheckOutcome.Duplicates ? SchemaImportWarningCode.Duplicates : SchemaImportWarningCode.CouldNotCheck,
                    });
            }
        }
    }

    #region State, hashes and changes

    /// <summary>The compared form of a schema: type, description, access levels and fields by name (RequiredOn left out for a legacy file).</summary>
    private static JsonObject? SchemaNode(SchemaDefinition? schema, bool isLegacy)
    {
        if (schema is null)
            return null;
        var fields = new JsonArray();
        foreach (var field in schema.Fields.Select(f => FieldNode(f, isLegacy)).OrderBy(f => f["name"]!.GetValue<string>(), StringComparer.Ordinal).ThenBy(Canonical, StringComparer.Ordinal))
            fields.Add(field);
        return new JsonObject
        {
            ["schemaType"] = schema.SchemaType.ToString(),
            ["description"] = schema.Description,
            ["access"] = new JsonObject
            {
                ["read"] = schema.ReadAccessLevel.ToString(),
                ["write"] = schema.WriteAccessLevel.ToString(),
                ["edit"] = schema.EditAccessLevel.ToString(),
                ["delete"] = schema.DeleteAccessLevel.ToString(),
            },
            ["fields"] = fields,
        };
    }

    private static JsonObject FieldNode(FieldDefinition field, bool isLegacy)
    {
        var enumValues = new JsonArray();
        foreach (var value in field.EnumValues ?? [])
            enumValues.Add(value);
        var node = new JsonObject
        {
            ["name"] = field.Name,
            ["type"] = field.Type,
            ["isArray"] = field.IsArray,
            ["enumValues"] = enumValues,
            ["isPIIData"] = field.IsPIIData,
            ["isUniqueData"] = field.IsUniqueData,
            ["description"] = field.Description,
            ["isReferenceField"] = field.IsReferenceField,
            ["referenceFieldType"] = field.ReferenceFieldType,
            ["readAccessLevel"] = field.ReadAccessLevel.ToString(),
            ["writeAccessLevel"] = field.WriteAccessLevel.ToString(),
            ["editAccessLevel"] = field.EditAccessLevel.ToString(),
            ["deleteAccessLevel"] = field.DeleteAccessLevel.ToString(),
            ["defaultValue"] = ToNode(field.DefaultValue),
        };
        if (!isLegacy)
            node["requiredOn"] = field.RequiredOn.ToString();
        return node;
    }

    private static IEnumerable<SchemaImportChange> SchemaChanges(JsonObject? current, JsonObject? incoming, bool isNew)
    {
        if (isNew || current is null || incoming is null)
            yield break;
        foreach (var property in new[] { "description", "schemaType" })
            if (Canonical(current[property]) != Canonical(incoming[property]))
                yield return Changed($"schema:{property}", $"Schema {property}", current[property], incoming[property]);
        var currentAccess = current["access"]!.AsObject();
        var incomingAccess = incoming["access"]!.AsObject();
        foreach (var level in new[] { "read", "write", "edit", "delete" })
            if (Canonical(currentAccess[level]) != Canonical(incomingAccess[level]))
                yield return Changed($"access:{level}", $"Access {level}", currentAccess[level], incomingAccess[level]);

        var fieldItems = (JsonObject? schema) => schema!["fields"]!.AsArray().Select(f => new Item(f!["name"]!.GetValue<string>(), Canonical(f), f!.AsObject())).ToList();
        foreach (var change in PropertyChanges(Match(fieldItems(current), fieldItems(incoming)), "field:", f => $"Field {((JsonObject)f)["name"]}", node => (JsonObject)node))
            yield return change;
    }

    private static Item PolicyItem(DataAccessPolicy policy)
    {
        var node = new JsonObject
        {
            ["policyDescription"] = policy.PolicyDescription,
            ["ruleGroup"] = ToNode(policy.RuleGroup),
            ["priority"] = policy.Priority,
            ["isAllowPolicy"] = policy.IsAllowPolicy,
        };
        if (policy.PolicyType == PolicyType.CLS)
        {
            var fieldNames = new JsonArray();
            foreach (var name in (policy.FieldNames ?? []).Order(StringComparer.Ordinal))
                fieldNames.Add(name);
            node["fieldNames"] = fieldNames;
        }

        return new Item($"{policy.PolicyType.ToString().ToLowerInvariant()}:{policy.PolicyName}:{policy.Operation}", Canonical(node), policy);
    }

    private sealed record RuleRef(string Field, ValidationRule Rule);

    private static Item RuleItem(string fieldName, ValidationRule rule)
    {
        var node = new JsonObject
        {
            ["value"] = ToNode(rule.Value),
            ["secondaryValue"] = ToNode(rule.SecondaryValue),
            ["errorMessage"] = rule.ErrorMessage,
            ["isActive"] = rule.IsActive,
            ["evaluationVersion"] = rule.EvaluationVersion,
            ["when"] = ToNode(rule.When),
            ["targetFilter"] = ToNode(rule.TargetFilter),
        };
        return new Item($"{fieldName}:{rule.Type}", Canonical(node), new RuleRef(fieldName, rule)) { Node = node };
    }

    private static Item IndexItem(string name, bool isUnique, IEnumerable<(string FieldName, int Direction)> fields, object value)
    {
        var keys = fields.ToList();
        var key = new JsonObject { ["fields"] = new JsonArray(keys.Select(k => (JsonNode)new JsonArray(k.FieldName, k.Direction)).ToArray()), ["unique"] = isUnique };
        return new Item(Canonical(key), Canonical(key), value) { Name = name, Text = IndexText(name, isUnique, keys) };
    }

    private static string IndexText(string name, bool isUnique, IEnumerable<(string FieldName, int Direction)> fields) =>
        Canonical(new JsonObject
        {
            ["name"] = name,
            ["isUnique"] = isUnique,
            ["fields"] = new JsonArray(fields.Select(f => (JsonNode)new JsonObject { ["fieldName"] = f.FieldName, ["direction"] = f.Direction }).ToArray()),
        });

    private static SchemaImportChange IndexChange(Item index, string kind) => new()
    {
        Field = $"index:{index.Name}",
        Label = $"Index {index.Name}",
        Kind = kind,
        Mine = kind == SchemaImportChangeKind.Removed ? index.Text : null,
        Incoming = kind == SchemaImportChangeKind.Added ? index.Text : null,
    };

    /// <summary>One compared item: its identity key, canonical value, the source object and, where needed, its node.</summary>
    internal sealed record Item(string Key, string Canonical, object Value)
    {
        public JsonObject? Node { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Text { get; init; } = string.Empty;
    }

    internal sealed class ItemDiff
    {
        public List<Item> Removed { get; } = [];
        public List<Item> Added { get; } = [];
        public List<(Item Mine, Item Incoming)> Changed { get; } = [];
    }

    /// <summary>Matches items by key; a key with more than one item on either side is shown as removed plus added.</summary>
    internal static ItemDiff Match(List<Item> current, List<Item> incoming)
    {
        var diff = new ItemDiff();
        var currentByKey = current.GroupBy(i => i.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var incomingByKey = incoming.GroupBy(i => i.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        foreach (var key in currentByKey.Keys.Union(incomingByKey.Keys).Order(StringComparer.Ordinal))
        {
            var mine = currentByKey.GetValueOrDefault(key) ?? [];
            var theirs = incomingByKey.GetValueOrDefault(key) ?? [];
            if (mine.Count == 1 && theirs.Count == 1)
            {
                if (mine[0].Canonical != theirs[0].Canonical)
                    diff.Changed.Add((mine[0], theirs[0]));
                continue;
            }

            diff.Removed.AddRange(mine);
            diff.Added.AddRange(theirs);
        }

        return diff;
    }

    /// <summary>Changes of items compared as a whole (policies): mine and incoming are the canonical values.</summary>
    private static IEnumerable<SchemaImportChange> WholeItemChanges(ItemDiff diff, string prefix, Func<DataAccessPolicy, string> label)
    {
        foreach (var item in diff.Removed)
            yield return new SchemaImportChange { Field = prefix + item.Key, Label = label((DataAccessPolicy)item.Value), Kind = SchemaImportChangeKind.Removed, Mine = item.Canonical };
        foreach (var item in diff.Added)
            yield return new SchemaImportChange { Field = prefix + item.Key, Label = label((DataAccessPolicy)item.Value), Kind = SchemaImportChangeKind.Added, Incoming = item.Canonical };
        foreach (var (mine, incoming) in diff.Changed)
            yield return new SchemaImportChange { Field = prefix + mine.Key, Label = label((DataAccessPolicy)incoming.Value), Kind = SchemaImportChangeKind.Changed, Mine = mine.Canonical, Incoming = incoming.Canonical };
    }

    private static IEnumerable<SchemaImportChange> PropertyChanges(ItemDiff diff, string prefix, Func<RuleRef, string> label) =>
        PropertyChanges(diff, prefix, value => label((RuleRef)value), _ => throw new InvalidOperationException(), useItemNode: true);

    private static IEnumerable<SchemaImportChange> PropertyChanges(ItemDiff diff, string prefix, Func<object, string> label, Func<object, JsonObject> node) =>
        PropertyChanges(diff, prefix, label, node, useItemNode: false);

    /// <summary>Changes of items with properties (fields, validation rules): added/removed per item, one change per differing property.</summary>
    private static IEnumerable<SchemaImportChange> PropertyChanges(ItemDiff diff, string prefix, Func<object, string> label, Func<object, JsonObject> node, bool useItemNode)
    {
        JsonObject NodeOf(Item item) => useItemNode ? item.Node! : node(item.Value);
        foreach (var item in diff.Removed)
            yield return new SchemaImportChange { Field = prefix + item.Key, Label = label(item.Value), Kind = SchemaImportChangeKind.Removed, Mine = item.Canonical };
        foreach (var item in diff.Added)
            yield return new SchemaImportChange { Field = prefix + item.Key, Label = label(item.Value), Kind = SchemaImportChangeKind.Added, Incoming = item.Canonical };
        foreach (var (mine, incoming) in diff.Changed)
        {
            var mineNode = NodeOf(mine);
            var incomingNode = NodeOf(incoming);
            foreach (var property in mineNode.Select(p => p.Key).Union(incomingNode.Select(p => p.Key)).Where(p => p != "name"))
            {
                if (Canonical(mineNode[property]) != Canonical(incomingNode[property]))
                    yield return Changed($"{prefix}{mine.Key}.{property}", $"{label(incoming.Value)} {property}", mineNode[property], incomingNode[property]);
            }
        }
    }

    private static SchemaImportChange Changed(string address, string label, JsonNode? mine, JsonNode? incoming) => new()
    {
        Field = address,
        Label = label,
        Kind = SchemaImportChangeKind.Changed,
        Mine = Text(mine),
        Incoming = Text(incoming),
    };

    /// <summary>A plain value as its text, an object or list as canonical JSON.</summary>
    private static string? Text(JsonNode? node) => node switch
    {
        null => null,
        JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
        JsonValue value => value.ToJsonString(),
        _ => Canonical(node),
    };

    private static JsonNode? ToNode(object? value) => value is null ? null : JsonSerializer.SerializeToNode(value, value.GetType(), _nodeOptions);

    private static string Canonical(JsonNode? node) => SchemaExchangeCodec.Canonicalize(node);

    /// <summary>Lower-case hex SHA-256 of the canonical JSON; null for no state.</summary>
    private static string? Hash(JsonNode? node) => node is null ? null : Sha256(Canonical(node));

    /// <summary>The hash of a part's items, sorted by key then canonical value, so order alone is never a change.</summary>
    private static string HashItems(IEnumerable<Item> items)
    {
        var array = new JsonArray();
        foreach (var item in items.OrderBy(i => i.Key, StringComparer.Ordinal).ThenBy(i => i.Canonical, StringComparer.Ordinal))
            array.Add(new JsonArray(item.Key, JsonNode.Parse(item.Canonical)));
        return Sha256(Canonical(array));
    }

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>Whether two rule lists of one field are the same, order aside.</summary>
    public static bool SameRules(IEnumerable<ValidationRule> current, IEnumerable<ValidationRule> incoming) =>
        HashItems(current.Select(r => RuleItem(string.Empty, r))) == HashItems(incoming.Select(r => RuleItem(string.Empty, r)));

    /// <summary>The schema's fingerprint: the hash of its part hashes (out-of-scope parts null); null when it does not exist.</summary>
    public static string? Fingerprint(SchemaImportAnalysisRow row) =>
        row.Stored is null
            ? null
            : Sha256(Canonical(new JsonObject
            {
                ["schema"] = row.Current.Schema,
                ["policies"] = row.Current.Policies,
                ["validations"] = row.Current.Validations,
                ["indexes"] = row.Current.Indexes,
            }));

    #endregion
}

/// <summary>The analysis of one import file.</summary>
public sealed class SchemaImportAnalysis
{
    public SchemaExportFile File { get; init; } = new();
    public bool PoliciesInScope { get; init; }
    public bool ValidationsInScope { get; init; }
    public bool IndexesInScope { get; init; }
    public List<SchemaImportAnalysisRow> Rows { get; } = [];

    /// <summary>The review as the preview returns it.</summary>
    public SchemaImportPreview ToPreview() => ToPreview(out _);

    /// <summary>The review as the preview returns it, with what its compare JSON budget did (for the preview log).</summary>
    public SchemaImportPreview ToPreview(out SchemaImportCompareJsonSummary compareJson)
    {
        var preview = new SchemaImportPreview
        {
            Format = File.IsLegacy ? "legacy" : "v2",
            ContentHash = File.ContentHash,
            Options = File.IsLegacy ? null : SchemaExchangeCodec.OptionNames(File.Options),
            Rows = Rows.Select(r => new SchemaImportPreviewRow
            {
                SchemaName = r.SchemaName,
                Status = r.Status,
                ReasonCode = r.ReasonCode,
                Reasons = r.Reasons,
                CurrentFingerprint = r.CurrentFingerprint,
                Requires = r.Requires,
                Warnings = r.Warnings,
                Changes = r.IsBlocked ? [] : r.Changes,
            }).ToList(),
        };
        // Only rows that are still changed after the requires check get compare JSON (a dependency-blocked row has none).
        compareJson = SchemaImportCompareJson.Fill(preview.Rows.Zip(Rows).Where(p => p.Second.Status == SchemaImportStatus.Changed));
        return preview;
    }
}

/// <summary>One schema of the file: its status, current and incoming part hashes, changes and what the job writes.</summary>
public sealed class SchemaImportAnalysisRow
{
    public int Index { get; init; }
    public SchemaExportDocument Document { get; init; } = new();
    public string SchemaName { get; init; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? ReasonCode { get; set; }
    public List<string> Reasons { get; } = [];
    public bool IsBlocked => Status == SchemaImportStatus.Blocked;

    /// <summary>The stored schema matched by name (null when new or not compared); the same object as <see cref="Incoming"/> when it exists.</summary>
    public SchemaDefinition? Stored { get; set; }

    /// <summary>The schema as the import stores it.</summary>
    public SchemaDefinition Incoming { get; set; } = new();
    public SchemaChangeType ChangeType { get; set; }

    public SchemaImportPartHashes Current { get; } = new();
    public SchemaImportPartHashes IncomingParts { get; } = new();
    public string? CurrentFingerprint => SchemaImportAnalyzer.Fingerprint(this);
    public bool HasChanges => Changes.Count > 0 || UniqueIndexOps.Count > 0;

    public List<string> Requires { get; set; } = [];
    internal List<SchemaImportAnalysisRow> RequiredRows { get; set; } = [];
    public List<SchemaImportChange> Changes { get; } = [];
    public List<SchemaImportWarning> Warnings { get; } = [];
    public List<UniqueIndexOp> UniqueIndexOps { get; } = [];

    public List<DataAccessPolicy> CurrentPolicies { get; set; } = [];
    public List<DataAccessPolicy> IncomingPolicies { get; set; } = [];
    internal SchemaImportAnalyzer.ItemDiff PolicyDiff { get; set; } = new();
    public List<DataValidation> CurrentValidations { get; set; } = [];
    public Dictionary<string, List<ValidationRule>> IncomingValidations { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The schema's listed index rows (never <c>_id</c> or 2dsphere).</summary>
    public List<SchemaIndexDefinition> CurrentIndexes { get; set; } = [];
    public List<SchemaIndexDefinition> IndexesToDrop { get; set; } = [];
    public List<ExportIndexDefinition> IndexesToCreate { get; set; } = [];

    /// <summary>The compared state of each side (schema node and in-scope part items), kept for the preview's compare JSON only.</summary>
    internal SchemaImportComparedState CurrentCompared { get; } = new();
    internal SchemaImportComparedState IncomingCompared { get; } = new();
}
