using System.Globalization;
using System.Text.Json;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Models.Constants;
using MongoDB.Bson;
using MongoDB.Bson.IO;

namespace DataGateway.DomainService.Helpers;

/// <summary>
/// Writes the records of the schema data export (spec #345 §6.5), one stored document at a time, to a
/// <see cref="Utf8JsonWriter"/>. A record keeps only the published schema's top-level fields and the system fields and
/// access lists, each only when present; <c>_id</c> is written as <c>ItemId</c>. Every PII path is left out (the
/// property is absent, not null or masked), also inside nested objects and arrays. <see cref="Projection"/> keeps the
/// top-level PII fields in the database.
/// </summary>
public sealed class SchemaDataRecordWriter
{
    public const string ItemIdProperty = nameof(GraphQlBaseEntity.ItemId);

    /// <summary>The system fields and access lists written when a record has them (blocks-genesis-net <c>BaseEntity</c>).</summary>
    public static readonly IReadOnlyList<string> SystemProperties =
    [
        "CreatedDate", "LastUpdatedDate", "CreatedBy", "LastUpdatedBy", "Language", "OrganizationId", "Tags",
        "Create", "Read", "Update", "Delete",
    ];

    private const string DateFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    private static readonly JsonWriterSettings ExtendedJson = new() { OutputMode = JsonOutputMode.RelaxedExtendedJson };

    private readonly HashSet<string> _properties;
    private readonly PiiNode _pii;

    /// <param name="entity">The entity of the live published version.</param>
    /// <param name="piiPaths">Its PII paths (<see cref="SchemaDataPiiPaths.Collect"/>).</param>
    /// <param name="dtos">The version's DTOs by name: their PII fields are left out at any depth, also below the
    /// nesting limit of <paramref name="piiPaths"/> (a DTO that contains itself).</param>
    public SchemaDataRecordWriter(SchemaDefinition entity, IReadOnlyCollection<string> piiPaths,
        IReadOnlyDictionary<string, SchemaDefinition>? dtos = null)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(piiPaths);

        _pii = PiiNode.Build(entity, dtos ?? new Dictionary<string, SchemaDefinition>(), piiPaths);
        _properties = new HashSet<string>(StringComparer.Ordinal) { ItemIdProperty };
        _properties.UnionWith(SystemProperties);
        _properties.UnionWith((entity.Fields ?? [])
            .Where(field => !string.IsNullOrEmpty(field.Name) && !SchemaDataPiiPaths.IsInnerCopy(field))
            .Select(field => field.Name));

        _properties.RemoveWhere(name => _pii.IsOmitted(name));
        Projection = BuildProjection(_properties);
    }

    /// <summary>The top-level properties a record may have, by their names in the file.</summary>
    public IReadOnlyCollection<string> Properties => _properties;

    /// <summary>
    /// The read's inclusion projection: the allowed top-level properties by stored name. Anything else (PII, draft-only or
    /// removed fields, <c>IsDeleted</c>, <c>DeletedDate</c>) never leaves the database.
    /// </summary>
    public BsonDocument Projection { get; }

    private static BsonDocument BuildProjection(HashSet<string> properties)
    {
        var projection = new BsonDocument();
        foreach (var name in properties.Where(name => name != ItemIdProperty).Order(StringComparer.Ordinal))
            projection[name] = 1;

        // _id is in every inclusion projection unless it is excluded by name.
        if (!properties.Contains(ItemIdProperty))
            projection[GraphQlConstant.DbEntityIdFieldName] = 0;
        return projection;
    }

    /// <summary>Writes <paramref name="record"/> as one JSON object, in stored property order.</summary>
    public void Write(Utf8JsonWriter writer, BsonDocument record)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(record);

        writer.WriteStartObject();
        foreach (var element in record)
        {
            var name = element.Name == GraphQlConstant.DbEntityIdFieldName ? ItemIdProperty : element.Name;
            // A stored "ItemId" property would duplicate the one written from _id.
            if (element.Name == ItemIdProperty || !_properties.Contains(name))
                continue;
            if (!_pii.TryGetChild(name, out var child))
                continue;

            writer.WritePropertyName(name);
            WriteValue(writer, element.Value, child);
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// One value by the export's rules: dates as UTC ISO 8601 with milliseconds and <c>Z</c>; ObjectIds as strings;
    /// numbers as JSON numbers (non-finite as "NaN", "Infinity", "-Infinity"); objects and arrays with the same rules;
    /// any other BSON type as its Relaxed Extended JSON form. <paramref name="pii"/> holds the PII paths below this value.
    /// </summary>
    internal static void WriteValue(Utf8JsonWriter writer, BsonValue value, PiiNode? pii)
    {
        switch (value.BsonType)
        {
            case BsonType.Document:
                WriteDocument(writer, value.AsBsonDocument, pii);
                break;
            case BsonType.Array:
                writer.WriteStartArray();
                foreach (var item in value.AsBsonArray)
                    WriteValue(writer, item, pii);
                writer.WriteEndArray();
                break;
            case BsonType.String:
                writer.WriteStringValue(value.AsString);
                break;
            case BsonType.ObjectId:
                writer.WriteStringValue(value.AsObjectId.ToString());
                break;
            case BsonType.Int32:
                writer.WriteNumberValue(value.AsInt32);
                break;
            case BsonType.Int64:
                writer.WriteNumberValue(value.AsInt64);
                break;
            case BsonType.Double:
                WriteDouble(writer, value.AsDouble);
                break;
            case BsonType.Decimal128:
                WriteDecimal(writer, value.AsDecimal128);
                break;
            case BsonType.Boolean:
                writer.WriteBooleanValue(value.AsBoolean);
                break;
            case BsonType.Null:
                writer.WriteNullValue();
                break;
            case BsonType.DateTime when value.AsBsonDateTime.IsValidDateTime:
                writer.WriteStringValue(value.ToUniversalTime().ToString(DateFormat, CultureInfo.InvariantCulture));
                break;
            default:
                WriteExtendedJson(writer, value);
                break;
        }
    }

    /// <summary>A nested object: its stored <c>_id</c> is its ItemId, as at the top level; PII below it is left out.</summary>
    private static void WriteDocument(Utf8JsonWriter writer, BsonDocument document, PiiNode? pii)
    {
        writer.WriteStartObject();
        var hasId = document.Contains(GraphQlConstant.DbEntityIdFieldName);
        foreach (var element in document)
        {
            if (hasId && element.Name == ItemIdProperty)
                continue;
            var name = element.Name == GraphQlConstant.DbEntityIdFieldName ? ItemIdProperty : element.Name;
            PiiNode? child = null;
            if (pii is not null && !pii.TryGetChild(name, out child))
                continue;
            writer.WritePropertyName(name);
            WriteValue(writer, element.Value, child);
        }

        writer.WriteEndObject();
    }

    private static void WriteDouble(Utf8JsonWriter writer, double value)
    {
        if (double.IsFinite(value))
            writer.WriteNumberValue(value);
        else
            writer.WriteStringValue(NonFinite(double.IsNaN(value), double.IsPositiveInfinity(value)));
    }

    private static void WriteDecimal(Utf8JsonWriter writer, Decimal128 value)
    {
        if (Decimal128.IsNaN(value) || Decimal128.IsInfinity(value))
            writer.WriteStringValue(NonFinite(Decimal128.IsNaN(value), Decimal128.IsPositiveInfinity(value)));
        else
            writer.WriteRawValue(value.ToString());
    }

    private static string NonFinite(bool isNaN, bool isPositive)
    {
        if (isNaN)
            return "NaN";
        return isPositive ? "Infinity" : "-Infinity";
    }

    /// <summary>The value's Relaxed Extended JSON form (a value of its own cannot be serialized outside a document).</summary>
    private static void WriteExtendedJson(Utf8JsonWriter writer, BsonValue value)
    {
        using var wrapped = JsonDocument.Parse(new BsonDocument("v", value).ToJson(ExtendedJson));
        wrapped.RootElement.GetProperty("v").WriteTo(writer);
    }

    /// <summary>
    /// The PII paths as a tree of property names: a leaf (no children) is a property to leave out; a node with children
    /// is an object (or array of objects) some of whose properties are left out.
    /// </summary>
    internal sealed class PiiNode
    {
        private readonly Dictionary<string, PiiNode> _children = new(StringComparer.Ordinal);

        private bool IsLeaf { get; set; }

        public static PiiNode Build(IEnumerable<string> paths) =>
            Build(new SchemaDefinition(), new Dictionary<string, SchemaDefinition>(), paths);

        /// <summary>
        /// The tree of <paramref name="entity"/>: its PII fields are leaves, and a field of a DTO type points at that
        /// type's node, shared by every field of that type (so a DTO that contains itself is followed to any depth).
        /// <paramref name="paths"/> are added on top (the dotted inner copies' flags).
        /// </summary>
        public static PiiNode Build(SchemaDefinition entity, IReadOnlyDictionary<string, SchemaDefinition> dtos, IEnumerable<string> paths)
        {
            var root = new PiiNode();
            AddFields(root, entity.Fields, dtos, new Dictionary<string, PiiNode>(StringComparer.OrdinalIgnoreCase));
            foreach (var path in paths)
                Add(root, path);
            return root;
        }

        private static void AddFields(PiiNode node, IEnumerable<FieldDefinition>? fields, IReadOnlyDictionary<string, SchemaDefinition> dtos,
            Dictionary<string, PiiNode> types)
        {
            foreach (var field in fields ?? [])
            {
                if (string.IsNullOrEmpty(field.Name) || SchemaDataPiiPaths.IsInnerCopy(field))
                    continue;
                if (field.IsPIIData)
                    node._children[field.Name] = new PiiNode { IsLeaf = true };
                else if (TypeNode(field.Type, dtos, types) is { } type && !node._children.ContainsKey(field.Name))
                    node._children[field.Name] = type;
            }
        }

        private static PiiNode? TypeNode(string? type, IReadOnlyDictionary<string, SchemaDefinition> dtos, Dictionary<string, PiiNode> types)
        {
            if (string.IsNullOrEmpty(type) || !dtos.TryGetValue(type, out var dto))
                return null;
            if (types.TryGetValue(type, out var node))
                return node;

            // Registered before its fields, so a field of its own type points back at it.
            types[type] = node = new PiiNode();
            AddFields(node, dto.Fields, dtos, types);
            return node;
        }

        private static void Add(PiiNode root, string path)
        {
            var segments = path.Split('.');
            var node = root;
            for (var i = 0; i < segments.Length; i++)
            {
                if (node._children.TryGetValue(segments[i], out var next) && next.IsLeaf)
                    return;
                if (i == segments.Length - 1)
                {
                    node._children[segments[i]] = new PiiNode { IsLeaf = true };
                    return;
                }

                // A copy for this path only: the node may be a DTO type's, shared with other fields.
                var copy = new PiiNode();
                if (next is not null)
                {
                    foreach (var (name, child) in next._children)
                        copy._children[name] = child;
                }

                node._children[segments[i]] = copy;
                node = copy;
            }
        }

        /// <summary>Whether the property <paramref name="name"/> below this node is left out entirely.</summary>
        public bool IsOmitted(string name) => _children.TryGetValue(name, out var child) && child.IsLeaf;

        /// <summary>
        /// False when <paramref name="name"/> is left out; otherwise true, with the PII paths below it (null when none).
        /// </summary>
        public bool TryGetChild(string name, out PiiNode? child)
        {
            if (!_children.TryGetValue(name, out var found))
            {
                child = null;
                return true;
            }

            child = found.IsLeaf ? null : found;
            return !found.IsLeaf;
        }
    }
}
