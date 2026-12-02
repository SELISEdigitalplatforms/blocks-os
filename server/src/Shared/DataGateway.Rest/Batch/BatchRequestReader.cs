using System.Text.Json;
using DataGateway.Rest.Parsing;

namespace DataGateway.Rest.Batch;

/// <summary>
/// The structure check of a batch body (data gateway batch spec §6.2, §6.3 step 2), strict and schema-free: an unknown,
/// repeated or wrongly typed property, a count out of range, an id or <c>op</c> that breaks its rule, a field the
/// operation does not take or lacks, an array off insert, too many records, too deep a body, an empty <c>where</c>, a
/// malformed literal upsert <c>itemId</c>, or a <c>where</c> over its depth or condition limit. The first failure, in
/// operation order, refuses the batch with <c>INVALID_BATCH</c> at its JSON path. No schema is read, so nothing about
/// any schema's fields can leak before the access gate.
/// </summary>
internal static class BatchRequestReader
{
    /// <summary>The most operations one batch may hold.</summary>
    public const int MaxOperations = 100;

    private const string AtomicField = "atomic";
    private const string StopOnErrorField = "stopOnError";
    private const string OperationsField = "operations";
    private const string IdField = "id";
    private const string OpField = "op";
    private const string SchemaField = "schema";
    private const string WhereField = "where";
    private const string ItemIdField = "itemId";
    private const string InputField = "input";
    private const string HardDeleteField = "hardDelete";

    private static readonly string[] TopLevelFields = [AtomicField, StopOnErrorField, OperationsField];
    private static readonly string[] OperationFields = [IdField, OpField, SchemaField, WhereField, ItemIdField, InputField, HardDeleteField];

    private static readonly Dictionary<string, BatchOperationKind> Kinds = new(StringComparer.Ordinal)
    {
        ["insert"] = BatchOperationKind.Insert,
        ["update"] = BatchOperationKind.Update,
        ["upsert"] = BatchOperationKind.Upsert,
        ["delete"] = BatchOperationKind.Delete,
    };

    public static BatchRequest Read(JsonElement body, RestLimits limits)
    {
        if (body.ValueKind != JsonValueKind.Object)
            throw BatchRefusalException.InvalidBatch(JsonText.Root, "The batch must be a JSON object.");

        var members = Members(body, "", TopLevelFields, index: null, id: null);
        var atomic = OptionalBool(members, AtomicField, AtomicField, defaultValue: true, index: null, id: null);
        var stopOnError = OptionalBool(members, StopOnErrorField, StopOnErrorField, defaultValue: false, index: null, id: null);
        if (!members.TryGetValue(OperationsField, out var operations))
            throw BatchRefusalException.InvalidBatch(OperationsField, "'operations' is required.");
        if (operations.ValueKind != JsonValueKind.Array)
            throw BatchRefusalException.InvalidBatch(OperationsField, "'operations' must be a JSON array.");
        var count = operations.GetArrayLength();
        if (count is 0 or > MaxOperations)
            throw BatchRefusalException.InvalidBatch(OperationsField, $"'operations' must hold 1 to {MaxOperations} operations; it holds {count}.");

        var read = new List<BatchOperation>(count);
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        var index = 0;
        foreach (var operation in operations.EnumerateArray())
        {
            var parsed = ReadOperation(operation, index, limits);
            if (parsed.Id is not null && !ids.TryAdd(parsed.Id, index))
                throw BatchRefusalException.InvalidBatch($"operations[{index}].{IdField}",
                    $"'operations[{index}].{IdField}' repeats the id of operations[{ids[parsed.Id]}]; ids must be unique.", index, parsed.Id);
            read.Add(parsed);
            index++;
        }
        return new BatchRequest(atomic, stopOnError, read);
    }

    private static BatchOperation ReadOperation(JsonElement operation, int index, RestLimits limits)
    {
        var prefix = $"operations[{index}]";
        if (operation.ValueKind != JsonValueKind.Object)
            throw BatchRefusalException.InvalidBatch(prefix, $"'{prefix}' must be a JSON object.", index);

        var id = LenientId(operation);
        var members = Members(operation, prefix, OperationFields, index, id);
        var context = new OperationContext(prefix, index, id, members);

        id = context.OptionalString(IdField);
        if (id is not null && !GatewayOperationSteps.IsValidItemId(id))
            throw context.Invalid(IdField, $"'{context.Path(IdField)}' must be 1-64 characters of letters, digits, '_' or '-'.");
        var kind = context.Kind();
        var schema = context.OptionalString(SchemaField) ?? throw context.Invalid(SchemaField, $"'{context.Path(SchemaField)}' is required.");

        context.CheckFields(kind);
        var where = context.Where(kind, limits);
        var itemId = context.ItemId();
        var input = context.Input(kind, limits);
        var hardDelete = OptionalBool(members, HardDeleteField, context.Path(HardDeleteField), defaultValue: false, index, id);
        return new BatchOperation(index, id, kind, schema, where, itemId, input, hardDelete);
    }

    /// <summary>The mode of a batch that may not have been read: <c>atomic</c> unless the body plainly says <c>false</c>.</summary>
    public static bool RequestedAtomic(JsonElement body) =>
        !(body.ValueKind == JsonValueKind.Object
          && body.TryGetProperty(AtomicField, out var atomic)
          && atomic.ValueKind == JsonValueKind.False);

    /// <summary>The operation's id when it is a plain string, so even a refusal of an earlier field can name the operation.</summary>
    private static string? LenientId(JsonElement operation)
    {
        try
        {
            return operation.TryGetProperty(IdField, out var id) && id.ValueKind == JsonValueKind.String && GatewayOperationSteps.IsValidItemId(id.GetString())
                ? id.GetString()
                : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The members of an object, each allowed name at most once; anything else refuses the batch.</summary>
    private static Dictionary<string, JsonElement> Members(JsonElement element, string prefix, string[] allowed, int? index, string? id)
    {
        var members = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            var name = Name(property, prefix, index, id);
            var path = Join(prefix, name);
            if (!allowed.Contains(name, StringComparer.Ordinal))
                throw BatchRefusalException.InvalidBatch(path, $"Unknown property '{path}'.", index, id);
            if (!members.TryAdd(name, property.Value))
                throw BatchRefusalException.InvalidBatch(path, $"Property '{path}' was given more than once.", index, id);
        }
        return members;
    }

    private static string Name(JsonProperty property, string prefix, int? index, string? id)
    {
        try
        {
            return property.Name;
        }
        catch (InvalidOperationException)
        {
            var path = prefix.Length == 0 ? JsonText.Root : prefix;
            throw BatchRefusalException.InvalidBatch(path, $"'{path}' has a property name that is not valid text.", index, id);
        }
    }

    private static bool OptionalBool(Dictionary<string, JsonElement> members, string name, string path, bool defaultValue, int? index, string? id)
    {
        if (!members.TryGetValue(name, out var value))
            return defaultValue;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw BatchRefusalException.InvalidBatch(path, $"'{path}' must be true or false.", index, id),
        };
    }

    private static string Join(string prefix, string name) => prefix.Length == 0 ? name : $"{prefix}.{name}";

    /// <summary>Reads the fields of one operation, every refusal naming the operation.</summary>
    private sealed class OperationContext(string prefix, int index, string? id, Dictionary<string, JsonElement> members)
    {
        /// <summary>The fields each operation takes; each is required there, except <c>hardDelete</c>.</summary>
        private static readonly Dictionary<BatchOperationKind, string[]> Allowed = new()
        {
            [BatchOperationKind.Insert] = [InputField],
            [BatchOperationKind.Update] = [WhereField, InputField],
            [BatchOperationKind.Upsert] = [ItemIdField, InputField],
            [BatchOperationKind.Delete] = [WhereField, HardDeleteField],
        };

        private static readonly string[] KindFields = [WhereField, ItemIdField, InputField, HardDeleteField];

        public string Path(string field) => $"{prefix}.{field}";

        public BatchRefusalException Invalid(string field, string message) =>
            BatchRefusalException.InvalidBatch(Path(field), message, index, id);

        public string? OptionalString(string field)
        {
            if (!members.TryGetValue(field, out var value))
                return null;
            if (value.ValueKind != JsonValueKind.String)
                throw Invalid(field, $"'{Path(field)}' must be a string.");
            try
            {
                return value.GetString();
            }
            catch (InvalidOperationException)
            {
                throw Invalid(field, $"'{Path(field)}' contains an invalid string.");
            }
        }

        public BatchOperationKind Kind()
        {
            var op = OptionalString(OpField) ?? throw Invalid(OpField, $"'{Path(OpField)}' is required.");
            return Kinds.TryGetValue(op, out var kind)
                ? kind
                : throw Invalid(OpField, $"'{Path(OpField)}' must be one of: insert, update, upsert, delete.");
        }

        /// <summary>Each field is allowed only on the operations that take it, and the required ones are there.</summary>
        public void CheckFields(BatchOperationKind kind)
        {
            var allowed = Allowed[kind];
            var name = BatchOperation.NameOf(kind);
            foreach (var field in KindFields)
            {
                var present = members.ContainsKey(field);
                if (present && !allowed.Contains(field))
                    throw Invalid(field, $"'{Path(field)}' is not allowed on {name}.");
                var required = field != HardDeleteField && allowed.Contains(field);
                if (!present && required)
                    throw Invalid(field, $"'{Path(field)}' is required on {name}.");
            }
        }

        public JsonElement? Where(BatchOperationKind kind, RestLimits limits)
        {
            if (!members.TryGetValue(WhereField, out var where))
                return null;
            if (where.ValueKind != JsonValueKind.Object)
                throw Invalid(WhereField, $"'{Path(WhereField)}' must be a JSON object.");
            if (!where.EnumerateObject().Any())
                throw Invalid(WhereField,
                    $"'{Path(WhereField)}' needs at least one condition; a {BatchOperation.NameOf(kind)} of every record is refused.");
            if (BatchWhereLimits.Check(where, limits) is { } limit)
                throw Invalid(WhereField, $"'{Path(WhereField)}': {limit}");
            return where;
        }

        public JsonElement? ItemId()
        {
            if (!members.TryGetValue(ItemIdField, out var itemId))
                return null;
            var valid = itemId.ValueKind switch
            {
                JsonValueKind.String => GatewayOperationSteps.IsValidItemId(ReadString(itemId)),
                // A $ref is checked with the others, once every operation is read.
                JsonValueKind.Object => BatchReferences.IsReference(itemId),
                _ => false,
            };
            if (!valid)
                throw Invalid(ItemIdField, $"'{Path(ItemIdField)}' must be 1-64 characters of letters, digits, '_' or '-', or a $ref.");
            return itemId;
        }

        public JsonElement? Input(BatchOperationKind kind, RestLimits limits)
        {
            if (!members.TryGetValue(InputField, out var input))
                return null;
            var path = Path(InputField);
            if (input.ValueKind == JsonValueKind.Array && kind == BatchOperationKind.Insert)
                CheckRecords(input, path, limits);
            else if (input.ValueKind != JsonValueKind.Object)
                throw Invalid(InputField, kind == BatchOperationKind.Insert
                    ? $"'{path}' must be a JSON object or an array of objects."
                    : $"'{path}' must be a JSON object; an array is accepted on insert only.");
            if (!WithinDepth(input, 1))
                throw Invalid(InputField, $"'{path}' is nested more than {JsonRecordReader.MaxDepth} levels deep.");
            return input;
        }

        private void CheckRecords(JsonElement records, string path, RestLimits limits)
        {
            var count = records.GetArrayLength();
            if (count == 0 || count > limits.MaxBulkItems)
                throw Invalid(InputField, $"'{path}' must hold 1 to {limits.MaxBulkItems} records; it holds {count}.");
            var position = 0;
            foreach (var record in records.EnumerateArray())
            {
                if (record.ValueKind != JsonValueKind.Object)
                    throw BatchRefusalException.InvalidBatch($"{path}[{position}]", $"'{path}[{position}]' must be a JSON object.", index, id);
                position++;
            }
        }

        /// <summary>The record reader's depth rule (the body is level 1); a <c>$ref</c> object is the string it stands for.</summary>
        private static bool WithinDepth(JsonElement element, int depth)
        {
            if (element.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array) || BatchReferences.IsReference(element))
                return true;
            if (depth > JsonRecordReader.MaxDepth)
                return false;
            return element.ValueKind == JsonValueKind.Array
                ? element.EnumerateArray().All(item => WithinDepth(item, depth + 1))
                : element.EnumerateObject().All(property => WithinDepth(property.Value, depth + 1));
        }

        private static string? ReadString(JsonElement value)
        {
            try
            {
                return value.GetString();
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }
}
