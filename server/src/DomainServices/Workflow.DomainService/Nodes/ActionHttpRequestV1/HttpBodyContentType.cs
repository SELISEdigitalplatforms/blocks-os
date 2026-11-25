using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Workflow.DomainService.Nodes.ActionHttpRequestV1
{
    /// <summary>
    /// How the HTTP Request step sends its <c>body</c> (saved as <c>bodyContentType</c>). The saved value is a
    /// camelCase name, matched without regard to case; anything else reads as <see cref="Json"/>.
    /// </summary>
    [JsonConverter(typeof(HttpBodyContentTypeConverter))]
    public enum HttpBodyContentType
    {
        Json = 0,
        Text,
        Xml,
        Html,
        FormUrlEncoded,
        Multipart,
        Binary,
        BinaryBase64,
    }

    /// <summary>
    /// Reads a known name (any case) as that member and anything else (missing, null, empty, a number, an
    /// object, an unknown name such as a media type) as <see cref="HttpBodyContentType.Json"/>, so loading a
    /// saved node never fails on this field. The saved workflow is never rewritten.
    /// </summary>
    public sealed class HttpBodyContentTypeConverter : JsonConverter<HttpBodyContentType>
    {
        public override HttpBodyContentType ReadJson(
            JsonReader reader, Type objectType, HttpBodyContentType existingValue, bool hasExistingValue, JsonSerializer serializer)
        {
            // Load the whole token so an object or array value is consumed, not left half-read.
            var token = JToken.Load(reader);
            return token.Type == JTokenType.String ? Parse(token.Value<string>()) : HttpBodyContentType.Json;
        }

        public override void WriteJson(JsonWriter writer, HttpBodyContentType value, JsonSerializer serializer)
        {
            ArgumentNullException.ThrowIfNull(writer);
            writer.WriteValue(ToName(value));
        }

        /// <summary>The member for a saved name, or <see cref="HttpBodyContentType.Json"/>.</summary>
        public static HttpBodyContentType Parse(string? value)
        {
            var text = value?.Trim() ?? string.Empty;
            // Enum.TryParse also accepts numbers ("3") and comma lists; only a plain name counts.
            if (text.Length == 0 || !text.All(char.IsLetterOrDigit) || !char.IsLetter(text[0]))
                return HttpBodyContentType.Json;
            return Enum.TryParse<HttpBodyContentType>(text, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
                ? parsed
                : HttpBodyContentType.Json;
        }

        /// <summary>The saved (camelCase) name, e.g. <c>formUrlEncoded</c>.</summary>
        public static string ToName(HttpBodyContentType value)
        {
            var name = value.ToString();
            return char.ToLowerInvariant(name[0]) + name[1..];
        }
    }
}
