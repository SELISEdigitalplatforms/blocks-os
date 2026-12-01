using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Validators;

namespace DataGateway.DomainService.Helpers;

/// <summary>
/// The schema export file (format version 2): writing it, its content hash and reading it back, including the
/// version 1 bare array. Export, import and the tests all go through here, so "the same file" means the same thing
/// everywhere.
/// </summary>
public static class SchemaExchangeCodec
{
    public const string NotAnExportFile = "The file is not a Blocks schema export file.";
    public const string InvalidOptions = "The file's Options are not valid.";
    /// <summary>The import job's file is not the one the user reviewed (its content hash differs from the review's).</summary>
    public const string ChangedAfterReview = "The file changed after your review. Review it again.";

    /// <summary>The message for a file of another <c>SchemaVersion</c>.</summary>
    public static string UnreadableVersion(string version) =>
        $"This file uses export version {version}, which this Blocks version cannot read.";

    /// <summary>The <c>Options</c> names, in the order a file lists them after <c>Schema</c>.</summary>
    private static readonly (SchemaExportOption Flag, string Name)[] _optionalParts =
    [
        (SchemaExportOption.AccessPolicies, nameof(SchemaExportOption.AccessPolicies)),
        (SchemaExportOption.ValidationRules, nameof(SchemaExportOption.ValidationRules)),
        (SchemaExportOption.Indexes, nameof(SchemaExportOption.Indexes)),
    ];

    /// <summary>How the file is written: PascalCase as the serializer names the models, indented, as before version 2.</summary>
    private static readonly JsonSerializerOptions _writeOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions _readOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary><c>Schema</c>, then each set part in the fixed order. Bits outside <see cref="SchemaExportOption.All"/> are ignored.</summary>
    public static List<string> OptionNames(SchemaExportOption option)
    {
        var names = new List<string> { nameof(SchemaExportOption.Schema) };
        names.AddRange(_optionalParts.Where(p => option.HasFlag(p.Flag)).Select(p => p.Name));
        return names;
    }

    /// <summary>The version 2 file for these documents, with its content hash.</summary>
    public static byte[] Write(List<SchemaExportDocument> schemas, SchemaExportOption option, DateTime exportedAt)
    {
        var optionsNode = JsonSerializer.SerializeToNode(OptionNames(option), _writeOptions);
        var schemasNode = JsonSerializer.SerializeToNode(schemas, _writeOptions);
        var root = new JsonObject
        {
            ["Format"] = SchemaExportFile.FormatName,
            ["SchemaVersion"] = SchemaExportFile.CurrentVersion,
            ["ExportedAt"] = exportedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["Options"] = optionsNode,
            ["ContentHash"] = ContentHash(optionsNode, schemasNode),
            ["Schemas"] = schemasNode,
        };
        return JsonSerializer.SerializeToUtf8Bytes(root, _writeOptions);
    }

    /// <summary>
    /// Reads a file of either version. Throws <see cref="SchemaImportValidationException"/> (with a message for the
    /// importing user) for an object that is not a readable version 2 file, and <see cref="InvalidOperationException"/>
    /// when the bytes are not JSON or do not deserialize, as the import always did.
    /// </summary>
    public static SchemaExportFile Read(byte[] bytes)
    {
        try
        {
            var root = JsonNode.Parse(bytes);
            if (root is JsonObject file)
                return ReadVersion2(file);

            // A JSON array (or null) is the version 1 file: deserialized exactly as before version 2.
            return new SchemaExportFile
            {
                SchemaVersion = SchemaExportFile.LegacyVersion,
                Options = SchemaExportOption.Schema,
                Schemas = JsonSerializer.Deserialize<List<SchemaExportDocument>>(bytes, _readOptions) ?? [],
            };
        }
        catch (SchemaImportValidationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to deserialize the schema import file: {ex.Message}", ex);
        }
    }

    private static SchemaExportFile ReadVersion2(JsonObject file)
    {
        if (!IsString(Member(file, "Format"), SchemaExportFile.FormatName))
            throw Invalid(NotAnExportFile);

        if (Member(file, "SchemaVersion") is not JsonValue version || version.GetValueKind() != JsonValueKind.Number)
            throw Invalid(NotAnExportFile);
        if (!version.TryGetValue<int>(out var number) || number != SchemaExportFile.CurrentVersion)
        {
            // The number as the file has it, cut short: it goes into the user's notification.
            var text = version.ToJsonString();
            throw Invalid(UnreadableVersion(text.Length <= 20 ? text : text[..20] + "…"));
        }

        var optionsNode = Member(file, "Options");
        var options = ParseOptions(optionsNode) ?? throw Invalid(InvalidOptions);

        var schemasNode = Member(file, "Schemas");
        if (schemasNode is not JsonArray)
            throw new JsonException("Schemas is not an array.");

        // The file's own ContentHash is not checked: a file edited after export imports like any other (as the
        // version 1 file always did). The hash is recomputed from the content and only ties the reviewed file to
        // the applied one; for an unedited file it equals the value the export wrote.
        return new SchemaExportFile
        {
            SchemaVersion = SchemaExportFile.CurrentVersion,
            Options = options,
            ExportedAt = Member(file, "ExportedAt") is JsonValue at && at.TryGetValue<DateTime>(out var exportedAt) ? exportedAt : null,
            ContentHash = ContentHash(optionsNode, schemasNode),
            Schemas = schemasNode.Deserialize<List<SchemaExportDocument>>(_readOptions) ?? [],
        };
    }

    /// <summary>The set parts, or null when a value is not one of the four names or <c>Schema</c> is missing.</summary>
    private static SchemaExportOption? ParseOptions(JsonNode? node)
    {
        if (node is not JsonArray array)
            return null;

        var option = SchemaExportOption.Schema;
        var hasSchema = false;
        foreach (var item in array)
        {
            if (item is not JsonValue value || value.GetValueKind() != JsonValueKind.String)
                return null;
            var name = value.GetValue<string>();
            if (name == nameof(SchemaExportOption.Schema))
            {
                hasSchema = true;
                continue;
            }

            var part = _optionalParts.FirstOrDefault(p => p.Name == name);
            if (part.Name is null)
                return null;
            option |= part.Flag;
        }

        return hasSchema ? option : null;
    }

    /// <summary>A member of the file's root object, its name matched case-insensitively.</summary>
    private static JsonNode? Member(JsonObject file, string name) =>
        file.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static bool IsString(JsonNode? node, string expected) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() == expected;

    private static SchemaImportValidationException Invalid(string message) => new([message]);

    /// <summary>
    /// The file's <c>ContentHash</c>: sha256 (lower-case hex) of the canonical <c>{"Options": …, "Schemas": …}</c>.
    /// Written straight from the two nodes, so it never re-parents them.
    /// </summary>
    public static string ContentHash(JsonNode? options, JsonNode? schemas)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("Options");
            Write(writer, options);
            writer.WritePropertyName("Schemas");
            Write(writer, schemas);
            writer.WriteEndObject();
        }

        return Convert.ToHexStringLower(SHA256.HashData(buffer.ToArray()));
    }

    /// <summary>
    /// The one canonical form, the same algorithm as the Proxy file's (<c>ProxyTransferCodec.Canonicalize</c>, which
    /// this project does not reference): object keys sorted (ordinal) at every depth, array order kept, no whitespace.
    /// </summary>
    public static string Canonicalize(JsonNode? node)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, node);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void Write(Utf8JsonWriter writer, JsonNode? node)
    {
        switch (node)
        {
            case null:
                writer.WriteNullValue();
                return;
            case JsonObject obj:
                writer.WriteStartObject();
                foreach (var (key, value) in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(key);
                    Write(writer, value);
                }

                writer.WriteEndObject();
                return;
            case JsonArray array:
                writer.WriteStartArray();
                foreach (var item in array)
                    Write(writer, item);

                writer.WriteEndArray();
                return;
            default:
                node.WriteTo(writer);
                return;
        }
    }
}
