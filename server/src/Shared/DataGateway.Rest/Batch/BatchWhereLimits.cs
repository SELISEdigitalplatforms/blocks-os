using System.Text.Json;

namespace DataGateway.Rest.Batch;

/// <summary>
/// The <c>where</c> limits of <see cref="Parsing.JsonWhereReader"/> (depth and condition count), checked without the
/// schema, so a batch is refused for them before any operation runs and before anything about the schema's fields is
/// read (spec §6.3 step 2). It counts as the reader does: the root filter is level 1; each <c>and</c> / <c>or</c> item
/// (at the root or inside another item) and each nested filter object adds a level; each operator key counts one
/// condition. Without the schema, an object whose keys are all operators is a field's operators, any other object a
/// nested filter (a DTO field's), and a <c>$ref</c> object a value. Anything else wrong with the filter is the reader's
/// to refuse when the operation runs.
/// </summary>
internal static class BatchWhereLimits
{
    private const string And = "and";
    private const string Or = "or";

    /// <summary>Every operator the reader accepts on some field type.</summary>
    private static readonly HashSet<string> Operators = new(StringComparer.Ordinal)
    {
        "eq", "neq", "contains", "startsWith", "endsWith", "in", "nin", "gt", "gte", "lt", "lte", "near", "within", "intersects",
    };

    /// <summary>
    /// The reader's message for the first limit <paramref name="where"/> breaks, in the order the reader would meet it,
    /// or null when it keeps both.
    /// </summary>
    public static string? Check(JsonElement where, RestLimits limits)
    {
        if (where.ValueKind != JsonValueKind.Object)
            return null;
        var counter = new Counter(limits);
        return counter.Filter(where, depth: 1, allowLogical: true) ? null : counter.Error;
    }

    private sealed class Counter(RestLimits limits)
    {
        private int _conditions;

        public string? Error { get; private set; }

        /// <summary>A filter object; false once a limit is broken (<see cref="Error"/> says which).</summary>
        public bool Filter(JsonElement filter, int depth, bool allowLogical)
        {
            if (depth > limits.MaxWhereDepth)
                return Fail($"The where filter is nested more than {limits.MaxWhereDepth} levels deep.");

            foreach (var property in filter.EnumerateObject())
            {
                var ok = allowLogical && (property.NameEquals(And) || property.NameEquals(Or))
                    ? Logical(property.Value, depth)
                    : Field(property.Value, depth);
                if (!ok)
                    return false;
            }
            return true;
        }

        private bool Logical(JsonElement items, int depth)
        {
            if (items.ValueKind != JsonValueKind.Array)
                return true;
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object && !Filter(item, depth + 1, allowLogical: true))
                    return false;
            }
            return true;
        }

        private bool Field(JsonElement value, int depth)
        {
            if (value.ValueKind != JsonValueKind.Object || BatchReferences.IsReference(value) || IsEmpty(value))
                return true;
            if (!IsOperators(value))
                return Filter(value, depth + 1, allowLogical: false);

            foreach (var _ in value.EnumerateObject())
            {
                if (++_conditions > limits.MaxWhereConditions)
                    return Fail($"The where filter has more than {limits.MaxWhereConditions} conditions.");
            }
            return true;
        }

        private static bool IsOperators(JsonElement value) =>
            value.EnumerateObject().All(property => Operators.Any(op => property.NameEquals(op)));

        private static bool IsEmpty(JsonElement value) => !value.EnumerateObject().Any();

        private bool Fail(string message)
        {
            Error = message;
            return false;
        }
    }
}
