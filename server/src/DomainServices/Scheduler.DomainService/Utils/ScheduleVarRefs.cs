using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Proxy.DomainService.Utils;

namespace Scheduler.DomainService.Utils
{
    /// <summary>
    /// <c>{{$VAR.name}}</c> configuration variables in a webhook schedule, with the grammar of
    /// <see cref="ProxyVarRef"/>. Header VALUES are substituted as plain text (header names never are). In the
    /// JSON payload only string values are substitution points, and the value is written JSON-escaped, so a
    /// secret holding a quote or backslash cannot break the body. The stored schedule only ever holds the token.
    /// </summary>
    internal static class ScheduleVarRefs
    {
        private const string _prefix = "{{$VAR.";
        private const string _suffix = "}}";

        // Relaxed: non-ASCII and HTML characters stay readable; quotes, backslashes and controls are still escaped.
        private static readonly JsonSerializerOptions _payloadWriteOptions = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        /// <summary>Every variable name in <paramref name="value"/>, in order, with duplicates.</summary>
        public static IEnumerable<string> NamesIn(string? value) =>
            ProxyVarRef.Tokens(value).Select(token => token[_prefix.Length..^_suffix.Length]);

        /// <summary>Every variable name in the header values (names are never resolved), in order, with duplicates.</summary>
        public static IEnumerable<string> HeaderNames(IEnumerable<KeyValuePair<string, string>>? headers) =>
            (headers ?? []).SelectMany(header => NamesIn(header.Value));

        /// <summary>
        /// The payload parsed for substitution, or <c>null</c> when it carries no token at all (it is then sent
        /// verbatim). Throws <see cref="JsonException"/> when it carries a token but is not valid JSON.
        /// </summary>
        public static JsonNode? ParsePayloadWithRefs(string? payload)
        {
            if (!ProxyVarRef.ContainsRef(payload))
            {
                return null;
            }

            return JsonNode.Parse(payload!) ?? throw new JsonException("The payload is the JSON literal null.");
        }

        /// <summary>Every variable name in the payload's string values, in order, with duplicates.</summary>
        public static IReadOnlyList<string> PayloadNames(JsonNode root)
        {
            var names = new List<string>();
            Map(root, text =>
            {
                names.AddRange(NamesIn(text));
                return text;
            });
            return names;
        }

        /// <summary>The payload with every token in a string value replaced by its value, as compact JSON.</summary>
        public static string SubstitutePayload(JsonNode root, IReadOnlyDictionary<string, string> values) =>
            Map(root, text => ProxyVarRef.ContainsRef(text) ? ProxyVarRef.Substitute(text, values) : text)!
                .ToJsonString(_payloadWriteOptions);

        /// <summary>A copy of <paramref name="node"/> with <paramref name="map"/> applied to every string value.</summary>
        private static JsonNode? Map(JsonNode? node, Func<string, string> map) => node switch
        {
            JsonObject obj => new JsonObject(obj.Select(property =>
                KeyValuePair.Create(property.Key, Map(property.Value, map)))),
            JsonArray array => new JsonArray(array.Select(item => Map(item, map)).ToArray()),
            JsonValue value when value.GetValueKind() == JsonValueKind.String =>
                JsonValue.Create(map(value.GetValue<string>())),
            null => null,
            _ => node.DeepClone(),
        };
    }
}
