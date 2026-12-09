using Blocks.Genesis.DataAccess.Evaluation;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using MongoDB.Bson;
using System.Collections;
using System.Text.RegularExpressions;
using Blocks.Genesis.Entities.Data;

namespace DataGateway.DomainService.Conversion;

/// <summary>
/// Converts GraphQL-typed where input (dictionary tree) to MongoDB filter document.
/// Validates field names against schema and rejects operator injection.
/// </summary>
public static class WhereToMongoFilterConverter
{
    private static readonly HashSet<string> AllowedStringOps = new(StringComparer.OrdinalIgnoreCase)
        { "eq", "neq", "contains", "startsWith", "endsWith", "in" };
    private static readonly HashSet<string> AllowedNumberOps = new(StringComparer.OrdinalIgnoreCase)
        { "eq", "neq", "gt", "gte", "lt", "lte", "in" };
    private static readonly HashSet<string> AllowedBoolOps = new(StringComparer.OrdinalIgnoreCase)
        { "eq", "neq" };
    private static readonly HashSet<string> AllowedDateTimeOps = new(StringComparer.OrdinalIgnoreCase)
        { "eq", "neq", "gt", "gte", "lt", "lte", "in" };
    private static readonly HashSet<string> AllowedGeoJsonOps = new(StringComparer.OrdinalIgnoreCase)
        { "eq", "neq", GeoJsonGeospatialFilter.Near, GeoJsonGeospatialFilter.Within, GeoJsonGeospatialFilter.Intersects };
    private static readonly HashSet<string> AllowedEnumOps = new(StringComparer.OrdinalIgnoreCase)
        { "eq", "neq", "in", "nin" };

    private static readonly HashSet<string> LogicalOperators = new(StringComparer.OrdinalIgnoreCase)
        { "or", "and" };

    /// <summary>Converts a gateway where filter (plain values only) to a MongoDB filter.</summary>
    public static BsonDocument? Convert(WhereNode? where, SchemaDefinitionExtended schema)
        => Convert(where?.Root, schema, "", null);

    /// <summary>
    /// Converts a gateway where filter (plain values only) to a MongoDB filter. <paramref name="leafRewrite"/>, when
    /// not null, is called for each converted scalar condition with the field's path as the where spells it
    /// (<c>Dto.Field</c> for a DTO's field) and the condition document, and its result replaces the condition; it
    /// must return a one-element document. With null the output is the same as without it.
    /// </summary>
    public static BsonDocument? Convert(
        WhereNode? where,
        SchemaDefinitionExtended schema,
        Func<string, BsonDocument, BsonDocument>? leafRewrite)
        => Convert(where?.Root, schema, "", leafRewrite);

    /// <summary>
    /// Converts a plain-valued where tree to a MongoDB BsonDocument filter. This is the GraphQL-free core: every
    /// value in the tree is a string, number, bool, date, list or nested dictionary.
    /// </summary>
    /// <param name="where">Dictionary representation of the where input (field -> operation object or nested where).</param>
    /// <param name="schema">Schema used to validate field names and types.</param>
    /// <param name="pathPrefix">Current path prefix for nested validation (e.g. "Address.").</param>
    /// <param name="leafRewrite">Optional hook applied to each scalar condition (see the <see cref="WhereNode"/> overload).</param>
    /// <returns>BsonDocument filter, or null if where is null/empty.</returns>
    public static BsonDocument? Convert(
        IReadOnlyDictionary<string, object?>? where,
        SchemaDefinitionExtended schema,
        string pathPrefix = "",
        Func<string, BsonDocument, BsonDocument>? leafRewrite = null)
    {
        if (where is null || where.Count == 0)
            return null;

        var allowedFields = GetAllowedFieldNames(schema, pathPrefix);
        var elements = new List<BsonElement>();

        if (string.IsNullOrEmpty(pathPrefix))
        {
            AddLogicalClause(elements, where, schema, "or", "$or", leafRewrite);
            AddLogicalClause(elements, where, schema, "and", "$and", leafRewrite);
        }

        foreach (var kv in where)
            AddFieldClauses(elements, kv.Key, kv.Value, schema, pathPrefix, allowedFields, leafRewrite);

        if (elements.Count == 0) return null;
        if (elements.Count == 1) return new BsonDocument(elements[0].Name, elements[0].Value);
        return new BsonDocument("$and", new BsonArray(elements.Select(e => new BsonDocument(e.Name, e.Value))));
    }

    /// <summary>Adds the <c>and</c> / <c>or</c> clause of a top-level where, when it has one.</summary>
    private static void AddLogicalClause(
        List<BsonElement> elements, IReadOnlyDictionary<string, object?> where, SchemaDefinitionExtended schema,
        string key, string mongoOp, Func<string, BsonDocument, BsonDocument>? leafRewrite)
    {
        if (!where.TryGetValue(key, out var value) || value == null)
            return;
        var clause = ConvertLogicalOperator(value, schema, key, mongoOp, leafRewrite);
        if (clause.HasValue)
            elements.Add(clause.Value);
    }

    /// <summary>Adds the clauses of one field of a where (a scalar condition, or a DTO's nested where).</summary>
    private static void AddFieldClauses(
        List<BsonElement> elements, string key, object? value, SchemaDefinitionExtended schema, string pathPrefix,
        HashSet<string> allowedFields, Func<string, BsonDocument, BsonDocument>? leafRewrite)
    {
        if (string.IsNullOrWhiteSpace(key) || key.StartsWith("$", StringComparison.Ordinal))
            throw Invalid($"Invalid or disallowed field name: '{key}'.");

        if (LogicalOperators.Contains(key))
            return;

        var fullPath = string.IsNullOrEmpty(pathPrefix) ? key : $"{pathPrefix}.{key}";
        if (!allowedFields.Contains(key))
            throw Invalid($"Field '{fullPath}' is not defined on the schema.");

        var fieldDef = GetFieldDefinition(schema, fullPath)
            ?? throw Invalid($"Field '{fullPath}' is not defined on the schema.");

        if (value is null) return;

        if (SchemaTypeHelper.IsScalar(fieldDef.Type))
            AddScalarClause(elements, fieldDef.Type, DbFieldName(key, pathPrefix, fullPath), fullPath, value, leafRewrite);
        else
            AddNestedClauses(elements, fullPath, value, schema, leafRewrite);
    }

    /// <summary>Adds a scalar field's condition, through <paramref name="leafRewrite"/> when given.</summary>
    private static void AddScalarClause(
        List<BsonElement> elements, string type, string dbFieldName, string fullPath, object value,
        Func<string, BsonDocument, BsonDocument>? leafRewrite)
    {
        var opBson = ConvertScalarOperation(type, dbFieldName, value);
        if (opBson != null && leafRewrite != null)
            opBson = leafRewrite(fullPath, opBson);
        if (opBson != null)
            elements.AddRange(opBson.Elements);
    }

    /// <summary>Adds a DTO's nested where, flattening its <c>$and</c> into the parent's clauses.</summary>
    private static void AddNestedClauses(
        List<BsonElement> elements, string fullPath, object value, SchemaDefinitionExtended schema,
        Func<string, BsonDocument, BsonDocument>? leafRewrite)
    {
        if (value is not IReadOnlyDictionary<string, object?> nestedWhere)
            throw Invalid($"Field '{fullPath}' must be filtered using its child fields.");
        var nested = Convert(nestedWhere, schema, fullPath, leafRewrite);
        if (nested == null || nested.ElementCount == 0)
            return;
        if (nested.ElementCount == 1 && nested.GetElement(0).Name == "$and")
        {
            foreach (var clause in nested["$and"].AsBsonArray.Select(x => x.AsBsonDocument))
                elements.Add(clause.GetElement(0));
        }
        else
        {
            elements.AddRange(nested.Elements);
        }
    }

    /// <summary>The stored path of a field: <c>ItemId</c> is stored as <c>_id</c>, also inside a DTO.</summary>
    private static string DbFieldName(string key, string pathPrefix, string fullPath)
    {
        if (key != nameof(GraphQlBaseEntity.ItemId))
            return fullPath;
        return string.IsNullOrEmpty(pathPrefix)
            ? GraphQlConstant.DbEntityIdFieldName
            : $"{pathPrefix}.{GraphQlConstant.DbEntityIdFieldName}";
    }

    /// <summary>
    /// Converts an <c>and</c> / <c>or</c> value. It must be a list and every item a filter object: anything else would
    /// silently drop a condition and widen the result, so it is rejected. An empty list adds no clause.
    /// </summary>
    private static BsonElement? ConvertLogicalOperator(
        object value, SchemaDefinitionExtended schema, string key, string mongoOp, Func<string, BsonDocument, BsonDocument>? leafRewrite)
    {
        var items = CoerceList(value)
            ?? throw Invalid($"'{key}' must be a list of filter objects.");
        if (items.Count == 0)
            return null;

        var clauses = new List<BsonDocument>();
        foreach (var item in items)
        {
            if (item is not IReadOnlyDictionary<string, object?> itemWhere)
                throw Invalid($"Each item in '{key}' must be a filter object.");
            var clause = Convert(itemWhere, schema, "", leafRewrite);
            if (clause != null)
                clauses.Add(clause);
        }

        if (clauses.Count == 0) return null;
        return new BsonElement(mongoOp, new BsonArray(clauses));
    }

    private static List<object?>? CoerceList(object? value)
    {
        switch (value)
        {
            case null:
                return null;
            case IList<object?> typed:
                return [.. typed];
            case string:
                return null;
            // A dictionary is IEnumerable too, but it is one filter object, not a list of them.
            case IDictionary<string, object?> or IReadOnlyDictionary<string, object?> or IDictionary:
                return null;
            case IEnumerable enumerable:
            {
                var list = new List<object?>();
                foreach (var item in enumerable)
                    list.Add(item);
                return list;
            }
            default:
                return null;
        }
    }

    private static BsonDocument? ConvertScalarOperation(string scalarType, string fieldName, object value)
    {
        var opDict = CoerceOperationDictionary(value);
        if (opDict is null)
            throw Invalid($"Scalar field '{fieldName}' must use an operation filter object.");
        if (opDict.Count == 0)
            return null;

        var allowedOps = GetAllowedOps(scalarType);
        var clauses = new List<BsonElement>();
        var geoPredicates = new List<BsonDocument>();

        foreach (var op in opDict)
        {
            if (op.Value is null) continue;
            var opKey = op.Key;
            if (string.IsNullOrWhiteSpace(opKey) || !allowedOps.Contains(opKey))
                throw Invalid($"Unsupported or invalid operator: '{opKey}' for type {scalarType}.");

            if (GeoJsonGeospatialFilter.IsGeospatialOperator(opKey))
            {
                geoPredicates.AddRange(GeoJsonGeospatialFilter.Build(opKey, op.Value, CoerceOperationDictionary, ToBsonValue));
                continue;
            }

            var mongoOp = MapOperatorToMongo(opKey);
            BsonValue bsonVal;
            if (mongoOp == "$regex")
            {
                var str = op.Value?.ToString() ?? string.Empty;
                var lowerOp = opKey.ToLowerInvariant();
                var pattern = lowerOp == "contains"
                    ? Regex.Escape(str)
                    : lowerOp == "startswith"
                        ? "^" + Regex.Escape(str)
                        : Regex.Escape(str) + "$";
                bsonVal = new BsonRegularExpression(pattern, "i");
            }
            else
                bsonVal = ToBsonValue(op.Value);

            if (mongoOp == "$eq" && bsonVal.BsonType == BsonType.String && string.IsNullOrEmpty(bsonVal.AsString))
                continue;

            clauses.Add(new BsonElement(mongoOp, bsonVal));
        }

        if (clauses.Count == 0 && geoPredicates.Count == 0) return null;
        if (geoPredicates.Count == 0)
            return new BsonDocument(fieldName, new BsonDocument(clauses));

        // Geospatial predicates are each their own clause on the field (see GeoJsonGeospatialFilter.Build),
        // so anything alongside them is split out and the lot combined with $and.
        var parts = new List<BsonDocument>();
        if (clauses.Count > 0)
            parts.Add(new BsonDocument(fieldName, new BsonDocument(clauses)));
        parts.AddRange(geoPredicates.Select(predicate => new BsonDocument(fieldName, predicate)));

        return parts.Count == 1 ? parts[0] : new BsonDocument("$and", new BsonArray(parts));
    }

    /// <summary>
    /// Converts an operand to BSON, descending into lists and objects.
    ///
    /// This replaced three separate branches that each called
    /// <c>BsonValue.Create</c> on their elements. That was fine while every
    /// operand was a scalar or a flat list of scalars, but a GeoJson operand is
    /// a whole geometry object — and because a dictionary is also
    /// <see cref="IEnumerable"/>, the old list branch would have turned
    /// <c>{ type: "Point", coordinates: [...] }</c> into a BsonArray of
    /// key/value pairs and quietly matched nothing. Recursing handles nested
    /// geometries, arrays of them, and every previously working case alike.
    /// </summary>
    private static BsonValue ToBsonValue(object? value)
    {
        switch (value)
        {
            case null:
                return BsonNull.Value;
            case BsonValue bson:
                return bson;
            case string:
                return BsonValue.Create(value);
            case IDictionary<string, object?> typedDictionary:
            {
                var document = new BsonDocument();
                foreach (var pair in typedDictionary)
                    document.Add(pair.Key, ToBsonValue(pair.Value));
                return document;
            }
            case IDictionary rawDictionary:
            {
                var document = new BsonDocument();
                foreach (DictionaryEntry entry in rawDictionary)
                {
                    if (entry.Key is string key)
                        document.Add(key, ToBsonValue(entry.Value));
                }
                return document;
            }
            case IEnumerable enumerable:
            {
                var array = new BsonArray();
                foreach (var item in enumerable)
                    array.Add(ToBsonValue(item));
                return array;
            }
            default:
                return BsonValue.Create(value);
        }
    }

    private static IReadOnlyDictionary<string, object?>? CoerceOperationDictionary(object value)
        => value as IReadOnlyDictionary<string, object?>;

    private static string MapOperatorToMongo(string opKey)
    {
        return opKey.ToLowerInvariant() switch
        {
            "eq" => "$eq",
            "neq" => "$ne",
            "gt" => "$gt",
            "gte" => "$gte",
            "lt" => "$lt",
            "lte" => "$lte",
            "in" => "$in",
            "nin" => "$nin",
            "contains" => "$regex",
            "startswith" => "$regex",
            "endswith" => "$regex",
            _ => throw Invalid($"Unsupported operator: '{opKey}'.")
        };
    }

    private static InvalidWhereFilterException Invalid(string message) => new(message);

    private static HashSet<string> GetAllowedOps(string scalarType)
    {
        return scalarType switch
        {
            "String" or "ID" => AllowedStringOps,
            "Int" or "Float" => AllowedNumberOps,
            "Boolean" => AllowedBoolOps,
            "DateTime" => AllowedDateTimeOps,
            GeoJsonValidator.TypeName => AllowedGeoJsonOps,
            SchemaTypeHelper.EnumTypeName => AllowedEnumOps,
            _ => AllowedStringOps
        };
    }

    private static HashSet<string> GetAllowedFieldNames(SchemaDefinitionExtended schema, string pathPrefix)
    {
        if (string.IsNullOrEmpty(pathPrefix))
            return schema.Fields.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var parts = pathPrefix.Split('.');
        var current = schema.Fields.AsEnumerable();
        for (var i = 0; i < parts.Length && current.Any(); i++)
        {
            var next = current.FirstOrDefault(f => f.Name.Equals(parts[i], StringComparison.OrdinalIgnoreCase));
            if (next?.Fields == null || !next.Fields.Any())
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            current = next.Fields;
        }
        return current.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static FieldDefinitionResponse? GetFieldDefinition(SchemaDefinitionExtended schema, string fullPath)
    {
        var parts = fullPath.Split('.');
        IList<FieldDefinitionResponse>? current = schema.Fields;
        FieldDefinitionResponse? last = null;
        foreach (var part in parts)
        {
            if (current == null) return null;
            last = current.FirstOrDefault(f => f.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (last == null) return null;
            current = last.Fields?.Count > 0 ? last.Fields : null;
        }
        return last;
    }
}

public sealed class InvalidWhereFilterException(string message) : ArgumentException(message)
{
    public string Code => "INVALID_WHERE_FILTER";
}
