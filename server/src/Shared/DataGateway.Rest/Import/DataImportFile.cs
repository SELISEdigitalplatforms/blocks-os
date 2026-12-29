using System.Text.Json;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Services;
using DataGateway.Rest.Entities;
using DataGateway.Rest.Parsing;

namespace DataGateway.Rest.Import;

/// <summary>
/// A parsed import file: a plain JSON array of records, or a file written by the schema data export
/// (<see cref="SchemaDataExportService"/>), whose records are in its <c>records</c> property. Disposing it releases the
/// parsed document, and with it <see cref="Items"/>.
/// </summary>
internal sealed class DataImportFile : IDisposable
{
    private const string ItemIdProperty = SchemaDataRecordWriter.ItemIdProperty;

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    private readonly JsonDocument _document;

    private DataImportFile(JsonDocument document, JsonElement records, bool isExport, IReadOnlySet<string> piiFieldsOmitted)
    {
        _document = document;
        Items = [.. records.EnumerateArray()];
        IsExport = isExport;
        PiiFieldsOmitted = piiFieldsOmitted;
    }

    /// <summary>The records in file order, 1 to <see cref="DataImportJob.MaxRecords"/>; an item may still be no object.</summary>
    public IReadOnlyList<JsonElement> Items { get; }

    /// <summary>Whether the schema data export wrote the file.</summary>
    public bool IsExport { get; }

    /// <summary>The paths of the PII fields the export left out; empty for a plain array.</summary>
    public IReadOnlySet<string> PiiFieldsOmitted { get; }

    /// <summary>
    /// The file's records for an import into <paramref name="schemaName"/>, or the job-level code of why it has none:
    /// <c>INVALID_FILE</c>, <c>EXPORT_VERSION_NOT_SUPPORTED</c> or <c>EXPORT_SCHEMA_MISMATCH</c>.
    /// </summary>
    public static (DataImportFile? File, string? ErrorCode) Parse(byte[] bytes, string schemaName)
    {
        var content = bytes.AsMemory();
        if (content.Span.StartsWith(Utf8Bom))
            content = content[Utf8Bom.Length..];
        // A record may nest as deep in an export file, where the records are one level further down.
        var isObject = content.Span.TrimStart(" \t\r\n"u8) is [(byte)'{', ..];
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = JsonRecordReader.MaxDepth + (isObject ? 2 : 1) });
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return (null, DataImportCodes.InvalidFile);
        }

        var root = document.RootElement;
        var isExport = IsExportFile(root);
        var error = isExport ? CheckExport(root, schemaName) : null;
        var records = root;
        if (error is null && ((isExport && !root.TryGetProperty("records", out records)) || !HasRecords(records)))
            error = DataImportCodes.InvalidFile;
        if (error is null)
            return (new DataImportFile(document, records, isExport, isExport ? OmittedPii(root) : new HashSet<string>()), null);

        document.Dispose();
        return (null, error);
    }

    private static bool HasRecords(JsonElement records) =>
        records.ValueKind == JsonValueKind.Array && records.GetArrayLength() is > 0 and <= DataImportJob.MaxRecords;

    private static bool IsExportFile(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && IsText(root, "format", SchemaDataExportService.Format);

    private static string? CheckExport(JsonElement root, string schemaName)
    {
        if (!root.TryGetProperty("formatVersion", out var version) || version.ValueKind != JsonValueKind.Number
            || !version.TryGetInt32(out var number) || number != SchemaDataExportService.FormatVersion)
            return DataImportCodes.ExportVersionNotSupported;
        return IsText(root, "schemaName", schemaName) ? null : DataImportCodes.ExportSchemaMismatch;
    }

    private static bool IsText(JsonElement root, string name, string expected) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.ValueEquals(expected);

    private static HashSet<string> OmittedPii(JsonElement root) =>
        root.TryGetProperty("piiFieldsOmitted", out var paths) && paths.ValueKind == JsonValueKind.Array
            ? paths.EnumerateArray().Where(path => path.ValueKind == JsonValueKind.String).Select(path => path.GetString()!).ToHashSet(StringComparer.Ordinal)
            : [];

    /// <summary>A record's own <c>ItemId</c>; null when it has none that is a non-empty string.</summary>
    public static string? ItemIdOf(JsonElement item) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(ItemIdProperty, out var id)
        && id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 } text
            ? text
            : null;

    /// <summary>
    /// The system properties an exported record carries that an insert into <paramref name="entity"/> refuses: the ones
    /// the gateway stamps itself, and those that are not fields of the schema. A schema's own field of such a name stays.
    /// </summary>
    public static IReadOnlySet<string> IgnoredProperties(EntityModel entity) =>
        SchemaDataRecordWriter.SystemProperties
            .Where(name => FieldPaths.Find(entity.Schema.Fields, name) is null || !WritableFields.IsWritable(name, WriteOperation.Insert))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary><paramref name="item"/> without its top-level <paramref name="ignored"/> properties; anything but an object as it is.</summary>
    public static JsonElement Without(JsonElement item, IReadOnlySet<string> ignored)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return item;
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var property in item.EnumerateObject().Where(property => !ignored.Contains(property.Name)))
                property.WriteTo(writer);
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    public void Dispose() => _document.Dispose();
}
