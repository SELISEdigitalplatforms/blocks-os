using System.Collections;
using Blocks.Genesis;
using Blocks.Genesis.DataAccess;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using MongoDB.Bson;

namespace DataGateway.DomainService.Gateway;

/// <summary>The data import's checks (<see cref="IGatewayImportChecks"/>): the insert's own checks, collecting every error.</summary>
public sealed partial class MongoGatewayDataEngine : IGatewayImportChecks
{
    internal const string ItemIdRepeatedMessage = "This ItemId appears more than once in the file.";
    internal const string ItemIdExistsMessage = "A record with this ItemId already exists.";

    /// <inheritdoc />
    public async Task<IReadOnlyList<GatewayRecordError>> ValidateInsertsAsync(EntityModel entity, IReadOnlyList<Dictionary<string, object?>?> records)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(records);
        var schema = entity.Schema;
        var parsed = Parsed(records);
        var errors = new List<GatewayRecordError>();

        // One "now" for the whole file, as the insert uses one for the whole batch.
        var now = DateTime.UtcNow;
        var principal = _principals.Current;
        using (GatewayOperationActivity.Measure(GatewayPhase.Validation))
        {
            foreach (var (index, input) in parsed)
            {
                CollectOrganizationErrors(input, principal, index, errors);
                ApplyFieldDefaults(input, schema, now);
                CollectRowErrors(input, schema, now, index, errors);
            }
        }

        var inputs = parsed.Select(p => p.Input).ToList();
        foreach (var error in await CollectReferenceErrorsAsync(schema, inputs, entity.References, maxErrors: null))
            errors.Add(new GatewayRecordError(parsed[error.InputIndex].Index, error.Path, error.Message, error.ValidationType));

        errors.AddRange(await CheckUniquenessAsync(entity, records));
        return errors;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<GatewayRecordError>> CheckUniquenessAsync(EntityModel entity, IReadOnlyList<Dictionary<string, object?>?> records)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(records);
        var schema = entity.Schema;
        var parsed = Parsed(records);
        var errors = new List<GatewayRecordError>();
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Validation);

        await CollectUniqueValueErrorsAsync(schema, parsed, errors);
        await CollectItemIdErrorsAsync(schema, parsed, errors);
        return errors;
    }

    /// <inheritdoc />
    public async Task<IReadOnlySet<string>> FindStoredItemIdsAsync(EntityModel entity, IReadOnlyCollection<string> itemIds)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(itemIds);
        if (itemIds.Count == 0)
            return new HashSet<string>();
        using var _ = GatewayOperationActivity.Measure(GatewayPhase.Validation);

        var ids = new BsonArray(itemIds);
        foreach (var itemId in itemIds)
        {
            if (ObjectId.TryParse(itemId, out var objectId))
                ids.Add(objectId);
        }
        return await StoredIdsAsync(entity.Schema, ids);
    }

    private static List<(int Index, Dictionary<string, object?> Input)> Parsed(IReadOnlyList<Dictionary<string, object?>?> records) =>
        records.Select((input, index) => (index, input)).Where(r => r.input is not null).Select(r => (r.index, r.input!)).ToList();

    /// <summary>The insert's organisation rule for one record; a principal that may set any organisation adds nothing.</summary>
    private static void CollectOrganizationErrors(Dictionary<string, object?> input, AccessPrincipal principal, int index, List<GatewayRecordError> errors)
    {
        try
        {
            RecordOrganizationRule.EnsureForInsert([input], principal);
        }
        catch (GatewayException ex) when (ex.FieldErrors is not null)
        {
            errors.AddRange(ex.FieldErrors.Select(e => new GatewayRecordError(index, e.Field, e.Message, e.ValidationType)));
        }
    }

    /// <summary>
    /// The insert's row checks for one record (<see cref="ValidateMutationInputOrThrow"/>), collected instead of thrown:
    /// the field validation rules on the values the record has. A field without a value is not an error in an import,
    /// so the required fields are not checked.
    /// </summary>
    private static void CollectRowErrors(Dictionary<string, object?> input, SchemaDefinitionExtended schema, DateTime now, int index, List<GatewayRecordError> errors)
    {
        // As the insert: markup is cleaned first, so the checks below see the text that is stored.
        var markup = MarkupGuard.Clean(input);
        errors.AddRange(WithoutMissingValueErrors(input.Validate(schema, null, now), input).Errors
            .Select(e => new GatewayRecordError(index, e.FieldName, e.Message, e.ValidationType))
            .Distinct());
        errors.AddRange(markup.RefusedPaths
            .Select(path => new GatewayRecordError(index, path, MarkupGuard.ErrorMessage(path), MarkupGuard.ValidationType)));
    }

    /// <summary><paramref name="result"/> without the errors that only say a field has no value: a NotEmpty rule's, or any rule's on such a field.</summary>
    private static DataValidationResult WithoutMissingValueErrors(DataValidationResult result, Dictionary<string, object?> input)
    {
        var kept = new DataValidationResult();
        foreach (var error in result.Errors)
        {
            if (error.ValidationType != nameof(ValidationType.NotEmpty) && !HasNoValue(input, error.FieldName.Split('.')))
                kept.AddError(error.FieldName, error.Message, error.ValidationType);
        }
        return kept;
    }

    /// <summary>Whether nothing is given at <paramref name="path"/> below <paramref name="value"/>; for a list, in none of its items.</summary>
    private static bool HasNoValue(object? value, ReadOnlySpan<string> path)
    {
        if (IsEmptyRequiredValue(value))
            return true;
        if (path.IsEmpty)
            return false;
        if (TryGetDictionary(value, out var fields))
        {
            // A path may name a list's item: Items[2].Name.
            var name = path[0].Split('[')[0];
            // The parsed input carries an ItemId as _id.
            if (name == ItemIdFieldName && !fields.ContainsKey(name))
                name = GraphQlConstant.DbEntityIdFieldName;
            return !fields.TryGetValue(name, out var child) || HasNoValue(child, path[1..]);
        }
        if (value is not IEnumerable items || value is string)
            return false;
        foreach (var item in items)
        {
            if (!HasNoValue(item, path))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Unique fields (as the insert's pre-check: <c>IsUniqueData</c>, scalar, not a list): every record holding a value
    /// that another record of the file holds too, and every record holding a value already stored.
    /// </summary>
    private async Task CollectUniqueValueErrorsAsync(SchemaDefinitionExtended schema, List<(int Index, Dictionary<string, object?> Input)> parsed, List<GatewayRecordError> errors)
    {
        var uniqueFields = schema.Fields.Where(f => f.IsUniqueData && SchemaTypeHelper.IsScalar(f.Type) && !f.IsArray).Select(f => f.Name).ToList();
        if (uniqueFields.Count == 0 || parsed.Count == 0)
            return;

        var inputs = parsed.Select(p => p.Input).ToList();
        var repeated = uniqueFields.ToDictionary(name => name, name => inputs
            .Where(input => input.TryGetValue(name, out var value) && value is not null)
            .GroupBy(input => BsonValue.Create(input[name]))
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet());
        var stored = await GetConflictingValuesAsync(schema, inputs, excludeIds: null);

        foreach (var (index, input) in parsed)
        {
            foreach (var name in uniqueFields)
            {
                if (!input.TryGetValue(name, out var value) || value is null)
                    continue;
                var key = BsonValue.Create(value);
                if (repeated[name].Contains(key))
                    errors.Add(new GatewayRecordError(index, name, $"Duplicate value for unique field '{name}' found within the same file.", UniqueValidationType));
                if (stored.TryGetValue(name, out var taken) && taken.Contains(key))
                    errors.Add(new GatewayRecordError(index, name, $"A record with the same value for '{name}' already exists.", UniqueValidationType));
            }
        }
    }

    /// <summary>
    /// Supplied ItemIds (the parsed input carries them as <c>_id</c>): every repeat after the first in the file, and the
    /// first holder of an ItemId already stored, soft-deleted records included (they keep their <c>_id</c>).
    /// </summary>
    private async Task CollectItemIdErrorsAsync(SchemaDefinitionExtended schema, List<(int Index, Dictionary<string, object?> Input)> parsed, List<GatewayRecordError> errors)
    {
        var firsts = new List<(int Index, string Id)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (index, input) in parsed)
        {
            if (!input.TryGetValue(GraphQlConstant.DbEntityIdFieldName, out var value) || value?.ToString() is not { Length: > 0 } id)
                continue;
            if (seen.Add(id))
                firsts.Add((index, id));
            else
                errors.Add(new GatewayRecordError(index, ItemIdFieldName, ItemIdRepeatedMessage, UniqueValidationType));
        }
        if (firsts.Count == 0)
            return;

        var existing = await StoredIdsAsync(schema, new BsonArray(firsts.Select(first => first.Id)));
        errors.AddRange(firsts
            .Where(first => existing.Contains(first.Id))
            .Select(first => new GatewayRecordError(first.Index, ItemIdFieldName, ItemIdExistsMessage, UniqueValidationType)));
    }

    /// <summary>Those of <paramref name="ids"/> the collection holds as an <c>_id</c>, as text.</summary>
    private async Task<HashSet<string>> StoredIdsAsync(SchemaDefinitionExtended schema, BsonArray ids)
    {
        var rows = await _repository.GetItemsAsync(
            schema.CollectionName,
            new BsonDocument(GraphQlConstant.DbEntityIdFieldName, new BsonDocument("$in", ids)),
            sort: null,
            projection: new BsonDocument(GraphQlConstant.DbEntityIdFieldName, 1),
            skip: 0,
            limit: ids.Count);
        return rows.Select(row => row[GraphQlConstant.DbEntityIdFieldName].ToString()!).ToHashSet(StringComparer.Ordinal);
    }
}
