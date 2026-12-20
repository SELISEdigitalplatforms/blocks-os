using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Blocks.DataTransfer;

/// <summary>
/// The wire JSON: web defaults (camelCase, case-insensitive read), nulls left out on write, dates as UTC ISO 8601
/// round-trip (<c>"o"</c>). Unknown properties are ignored on read.
/// </summary>
public static class DataTransferJson
{
    public static JsonSerializerOptions Options { get; } = Create(indented: false);

    internal static JsonSerializerOptions Indented { get; } = Create(indented: true);

    private static JsonSerializerOptions Create(bool indented)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = indented,
        };
        options.Converters.Add(new UtcDateTimeConverter());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    /// <summary>
    /// <paramref name="value"/> as a JSON tree with case-sensitive keys. <see cref="JsonSerializer.SerializeToNode(object?, Type, JsonSerializerOptions?)"/>
    /// with <see cref="Options"/> would make every nested object compare keys case-insensitively (web defaults), and
    /// stored data such as node parameters may hold keys that differ only in letter case (<c>havebody</c> and
    /// <c>haveBody</c>): such an object throws on first lookup.
    /// </summary>
    public static JsonNode? ToNode(object? value, Type type) =>
        value is null ? null : JsonNode.Parse(JsonSerializer.SerializeToUtf8Bytes(value, type, Options));

    /// <summary><paramref name="value"/> as a JSON object with case-sensitive keys (see <see cref="ToNode"/>).</summary>
    public static JsonObject ToObject<T>(T value) where T : class => ToNode(value, typeof(T))!.AsObject();

    /// <summary>A date as UTC text in the round-trip format. An unspecified kind is read as UTC.</summary>
    internal static string FormatDate(DateTime value) => ToUtc(value).ToString("o", CultureInfo.InvariantCulture);

    internal static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    private sealed class UtcDateTimeConverter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            ToUtc(reader.GetDateTime());

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
            writer.WriteStringValue(FormatDate(value));
    }
}
