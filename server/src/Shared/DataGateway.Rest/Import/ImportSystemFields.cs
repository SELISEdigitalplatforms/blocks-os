using System.Text.Json;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.Rest.Entities;
using DataGateway.Rest.Parsing;

namespace DataGateway.Rest.Import;

/// <summary>
/// One item of an import file taken apart: <see cref="Body"/> is the item without its system fields, read as any insert;
/// <see cref="Values"/> are its system fields' values, stored as sent instead of the gateway's own.
/// </summary>
internal sealed record ImportItem(JsonElement Body, IReadOnlyDictionary<string, object?> Values, IReadOnlyList<GatewayFieldError> Errors);

/// <summary>
/// The system fields an import file may set, which every other insert refuses or stamps itself: the audit fields and the
/// access lists (<see cref="SchemaDataRecordWriter.SystemProperties"/>, what the data export writes). A field left out,
/// or null, is stamped as on any insert. <c>IsDeleted</c> and <c>DeletedDate</c> are not among them.
/// </summary>
internal static class ImportSystemFields
{
    private const string AccessListType = "OperationAccess";

    private static readonly string[] Dates = ["CreatedDate", "LastUpdatedDate"];
    private static readonly string[] AccessLists = ["Create", "Read", "Update", "Delete"];
    private static readonly string[] AccessListParts = ["Roles", "UserIds", "Permissions"];
    private const string Tags = "Tags";

    private static readonly IReadOnlyDictionary<string, object?> NoValues = new Dictionary<string, object?>();

    /// <summary>
    /// The system fields of <paramref name="entity"/> read here. One an insert takes as a regular field (Tags, Language,
    /// OrganizationId, or a schema's own field that only shares an access list's name) stays in the record.
    /// </summary>
    public static IReadOnlySet<string> Of(EntityModel entity) =>
        SchemaDataRecordWriter.SystemProperties
            .Where(name => FieldPaths.Find(entity.Schema.Fields, name) is not { } field
                || !WritableFields.IsWritable(name, WriteOperation.Insert)
                || (AccessLists.Contains(name) && field.Type == AccessListType))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Takes <paramref name="item"/> apart; one that is no object, or has no system field, is its own body.</summary>
    public static ImportItem Split(JsonElement item, IReadOnlySet<string> systemFields)
    {
        if (item.ValueKind != JsonValueKind.Object || !TryGetNames(item, out var names) || !names.Exists(systemFields.Contains))
            return new ImportItem(item, NoValues, []);

        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var errors = new List<GatewayFieldError>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (name, value) in names.Zip(item.EnumerateObject(), (name, property) => (name, property.Value)))
            {
                if (systemFields.Contains(name))
                {
                    ReadInto(values, errors, seen, name, value);
                    continue;
                }
                writer.WritePropertyName(name);
                // The value as written, so a number keeps its digits and a bad string is still the record reader's to refuse.
                writer.WriteRawValue(value.GetRawText(), skipInputValidation: true);
            }
            writer.WriteEndObject();
        }

        using var body = JsonDocument.Parse(stream.ToArray());
        return new ImportItem(body.RootElement.Clone(), values, errors);
    }

    /// <summary>The property names in order; false when one is not valid text, which the record reader refuses.</summary>
    private static bool TryGetNames(JsonElement item, out List<string> names)
    {
        names = [];
        try
        {
            foreach (var property in item.EnumerateObject())
                names.Add(JsonText.Name(property, string.Empty));
            return true;
        }
        catch (RestRequestException)
        {
            return false;
        }
    }

    private static void ReadInto(Dictionary<string, object?> values, List<GatewayFieldError> errors, HashSet<string> seen, string name, JsonElement value)
    {
        try
        {
            if (!seen.Add(name))
                throw RestRequestException.ForField(name, $"Field '{name}' was given more than once.", FieldPaths.InvalidKeyType);
            if (value.ValueKind != JsonValueKind.Null)
                values[name] = Read(name, value);
        }
        catch (RestRequestException ex) when (ex.Errors is { Count: > 0 })
        {
            errors.AddRange(ex.Errors);
        }
    }

    private static object Read(string name, JsonElement value)
    {
        if (Dates.Contains(name))
        {
            return value.ValueKind == JsonValueKind.String && RestDateTime.TryParse(JsonText.String(value, name), out var date)
                ? date
                : throw JsonWhereReader.Expected(name, "an ISO-8601 date-time with an offset or 'Z'");
        }
        if (AccessLists.Contains(name))
            return ReadAccessList(name, value);
        return name == Tags ? ReadTexts(name, value) : ReadText(name, value);
    }

    private static Dictionary<string, object?> ReadAccessList(string name, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw JsonWhereReader.Expected(name, "an object");
        var access = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            var part = JsonText.Name(property, name);
            var path = FieldPaths.Join(name, part);
            if (!AccessListParts.Contains(part))
                throw FieldPaths.UnknownField(path, null);
            if (property.Value.ValueKind != JsonValueKind.Null)
                access[part] = ReadTexts(path, property.Value);
        }
        return access;
    }

    private static List<object?> ReadTexts(string path, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
            throw JsonWhereReader.Expected(path, "an array");
        return [.. value.EnumerateArray().Select((item, index) => ReadText($"{path}[{index}]", item))];
    }

    private static string ReadText(string path, JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? JsonText.String(value, path) : throw JsonWhereReader.Expected(path, "a string");
}
