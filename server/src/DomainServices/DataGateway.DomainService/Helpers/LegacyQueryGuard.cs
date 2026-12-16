using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Models.Constants;
using MongoDB.Bson;

namespace DataGateway.DomainService.Helpers;

/// <summary>
/// Holds the legacy raw-JSON <c>filter</c> and <c>sort</c> to the fields the entity declares, as the typed
/// <c>where</c> and <c>order</c> are. A stored field the entity does not declare is never returned, but filtering,
/// counting or sorting by it reveals its value one guess at a time (<c>{"Password": {"$regex": "^a"}}</c>).
///
/// Operators are an allowlist: the ones that compare the field they are written on. <c>$expr</c>, <c>$jsonSchema</c>
/// and <c>$text</c> name or search other fields in their operand, so they are refused, as is any unknown operator.
/// Field names are matched by exact case, as MongoDB matches them. Runs <see cref="MongoFilterGuard"/> first.
/// </summary>
public static class LegacyQueryGuard
{
    public const string FieldErrorCode = "DATA_GATEWAY_FIELD_NOT_ALLOWED";

    private const string FilterArgument = "filter";
    private const string SortArgument = "sort";
    private const string Not = "$not";
    private const string ElemMatch = "$elemMatch";
    private const string All = "$all";

    private static readonly HashSet<string> LogicalOperators = new(StringComparer.Ordinal) { "$and", "$or", "$nor" };

    private static readonly HashSet<string> RangeOperators = new(StringComparer.Ordinal) { "$gt", "$gte", "$lt", "$lte" };

    private static readonly HashSet<string> FieldOperators = new(StringComparer.Ordinal)
    {
        "$eq", "$ne", "$gt", "$gte", "$lt", "$lte", "$in", "$nin", Not,
        "$exists", "$type", "$regex", "$options", "$mod",
        All, ElemMatch, "$size",
        "$geoWithin", "$geoIntersects", "$near", "$nearSphere", "$maxDistance", "$minDistance",
    };

    // Written on every record by the gateway, so usable even when an older schema does not list them.
    private static readonly HashSet<string> SystemFields = new(FieldDefinitionMapper.DefaultFieldDescriptions.Keys, StringComparer.Ordinal)
    {
        GraphQlConstant.DbEntityIdFieldName,
        nameof(GraphQlBaseEntity.IsDeleted),
        nameof(GraphQlBaseEntity.DeletedDate),
    };

    /// <summary>Returns <paramref name="filter"/>, or throws <see cref="GatewayException"/> when it is not allowed.</summary>
    public static BsonDocument EnsureFilter(BsonDocument filter, SchemaDefinitionExtended schema)
    {
        // First: it also bounds the nesting, so the walk below cannot exhaust the stack.
        MongoFilterGuard.EnsureSafe(filter, FilterArgument);
        CheckQuery(filter, schema, prefix: "");
        return filter;
    }

    /// <summary>Returns <paramref name="sort"/>, or throws <see cref="GatewayException"/> when it names an undeclared field.</summary>
    public static BsonDocument? EnsureSort(BsonDocument? sort, SchemaDefinitionExtended schema)
    {
        foreach (var name in sort?.Names ?? [])
            EnsureDeclared(name, schema, SortArgument);
        return sort;
    }

    /// <summary>A query document: fields and logical operators. <paramref name="prefix"/> is the path of an enclosing <c>$elemMatch</c>.</summary>
    private static void CheckQuery(BsonDocument query, SchemaDefinitionExtended schema, string prefix)
    {
        foreach (var element in query)
        {
            if (LogicalOperators.Contains(element.Name))
            {
                // Anything but a list of query documents is MongoDB's own error.
                foreach (var branch in (element.Value as BsonArray ?? []).OfType<BsonDocument>())
                    CheckQuery(branch, schema, prefix);
                continue;
            }

            if (IsOperator(element.Name))
                ThrowOperator(element.Name);

            var path = prefix.Length == 0 ? element.Name : $"{prefix}.{element.Name}";
            EnsureDeclared(path, schema, FilterArgument);
            CheckCondition(element.Value, schema, path);
        }
    }

    /// <summary>The condition on a declared field: operators, or a plain value (an exact match, which needs no check).</summary>
    private static void CheckCondition(BsonValue condition, SchemaDefinitionExtended schema, string path)
    {
        if (condition is not BsonDocument operators || !StartsWithOperator(operators))
            return;

        foreach (var (name, operand) in operators.Select(e => (e.Name, e.Value)))
        {
            // Comparing a whole object by range orders it by every field stored in it, declared or not.
            if (!FieldOperators.Contains(name) || (RangeOperators.Contains(name) && operand is BsonDocument))
                ThrowOperator(name);

            switch (name)
            {
                case Not:
                    CheckCondition(operand, schema, path);
                    break;
                case All:
                    foreach (var item in operand as BsonArray ?? [])
                        CheckCondition(item, schema, path);
                    break;
                case ElemMatch when operand is BsonDocument match:
                    // Either operators on the item itself or a query on the item's fields.
                    if (StartsWithOperator(match) && !LogicalOperators.Contains(match.GetElement(0).Name))
                        CheckCondition(match, schema, path);
                    else
                        CheckQuery(match, schema, path);
                    break;
            }
        }
    }

    private static void EnsureDeclared(string path, SchemaDefinitionExtended schema, string argument)
    {
        if (IsDeclared(path, schema))
            return;

        Throw(FieldErrorCode, $"Argument '{argument}' cannot use '{path}': it is not a field of this entity.");
    }

    /// <summary>Whether every step of a dotted path is declared. Array positions (<c>Lines.0</c>) are skipped.</summary>
    private static bool IsDeclared(string path, SchemaDefinitionExtended schema)
    {
        var segments = path.Split('.');
        if (SystemFields.Contains(segments[0]))
            return true;

        IEnumerable<FieldDefinitionResponse>? fields = schema.Fields;
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (i > 0 && (segment == GraphQlConstant.DbEntityIdFieldName || IsArrayPosition(segment)))
                continue;

            var field = fields?.FirstOrDefault(f => string.Equals(f.Name, segment, StringComparison.Ordinal));
            if (field is null)
                return false;
            // A scalar (GeoJson and Json included) is returned whole, so nothing under it is hidden.
            if (SchemaTypeHelper.IsScalar(field.Type))
                return true;
            fields = field.Fields;
        }
        return true;
    }

    private static bool IsArrayPosition(string segment) => segment.Length > 0 && segment.All(char.IsAsciiDigit);

    private static bool IsOperator(string name) => name.StartsWith('$');

    private static bool StartsWithOperator(BsonDocument document) =>
        document.ElementCount > 0 && IsOperator(document.GetElement(0).Name);

    [DoesNotReturn]
    private static void ThrowOperator(string name) =>
        Throw(MongoFilterGuard.ErrorCode, $"Argument '{FilterArgument}' cannot use '{name}' here: the operator is not allowed.");

    [DoesNotReturn]
    private static void Throw(string code, string message)
    {
        GatewayOperationActivity.MarkFailed(Activity.Current, GatewayFailureKind.Validation, message, code);
        throw new GatewayException(code, message);
    }
}
