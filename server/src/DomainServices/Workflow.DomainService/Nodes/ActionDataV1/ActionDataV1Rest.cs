using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using Workflow.DomainService.Utils;

namespace Workflow.DomainService.Nodes.ActionDataV1
{
    /// <summary>
    /// Pure helpers of the Data Action node's REST mode: method check, path filling and guard, query building and
    /// mapping of the gateway's answers to output items. Kept apart from <see cref="ActionDataV1Node"/> (excluded from
    /// coverage) so every rule here is unit tested.
    /// </summary>
    internal static class ActionDataV1Rest
    {
        internal const string UnsupportedMethodCode = "UNSUPPORTED_METHOD";
        internal const string PathRefusedCode = "PATH_REFUSED";
        internal const string InvalidJsonBodyCode = "INVALID_JSON_BODY";
        internal const string UnexpectedResponseCode = "UNEXPECTED_RESPONSE";

        /// <summary>The methods the Data REST gateway serves, in the playground's order.</summary>
        internal static readonly IReadOnlyList<string> Methods = ["GET", "POST", "PATCH", "PUT", "DELETE"];

        private static readonly TimeSpan _regexTimeout = TimeSpan.FromSeconds(2);

        // Same token shape as NodeExecutorBase.parseExpression.
        private static readonly Regex _expressionToken = new(@"\{\{([^{}]+)\}\}", RegexOptions.None, _regexTimeout);

        // The one colon a first segment may hold: an entity name and a custom-method verb, e.g. "E:deleteMany".
        // \z, not $: in .NET "$" also matches before a final "\n", which JavaScript's does not ("/E:query%0A").
        private static readonly Regex _customMethod = new(@"^[A-Za-z0-9_]{1,50}:[A-Za-z]+\z", RegexOptions.None, _regexTimeout);

        private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        /// <summary>REST runs only for <c>requestMode</c> "rest" (any case); anything else keeps the Raw Query / Guided switch.</summary>
        internal static bool IsRestMode(string? requestMode)
            => string.Equals(requestMode?.Trim(), "rest", StringComparison.OrdinalIgnoreCase);

        /// <summary>The upper-cased method when it is one of <see cref="Methods"/>; otherwise null.</summary>
        internal static string? NormalizeMethod(string? method)
        {
            var normalized = (method ?? string.Empty).Trim().ToUpperInvariant();
            return Methods.Contains(normalized) ? normalized : null;
        }

        /// <summary>
        /// Replaces each <c>{{expr}}</c> of <paramref name="template"/> with its value, percent-encoded as one segment
        /// (<see cref="Uri.EscapeDataString(string)"/>), so a value never adds a <c>/</c>, <c>?</c> or <c>#</c>.
        /// Literal text stays as typed, so a path copied from the playground is unchanged.
        /// </summary>
        /// <param name="resolve">Resolves one whole token (e.g. <c>{{$json.id}}</c>) for the current item.</param>
        /// <param name="valueAddsColonToFirstSegment">True when a value in the first segment holds a <c>:</c>. The gateway
        /// decodes <c>%3A</c> and would route it as a custom-method verb, which a value must never choose (C4).</param>
        internal static string FillPath(string? template, Func<string, string?> resolve, out bool valueAddsColonToFirstSegment)
        {
            valueAddsColonToFirstSegment = false;
            if (string.IsNullOrEmpty(template)) return string.Empty;

            var sb = new StringBuilder(template.Length + 16);
            var position = 0;
            // A path starts with "/"; the first segment ends at the next literal "/".
            var inFirstSegment = true;
            foreach (Match match in _expressionToken.Matches(template))
            {
                var literal = template[position..match.Index];
                inFirstSegment = inFirstSegment && !EndsFirstSegment(sb.Length, literal);
                sb.Append(literal);

                var value = resolve(match.Value) ?? string.Empty;
                if (inFirstSegment && value.Contains(':', StringComparison.Ordinal)) valueAddsColonToFirstSegment = true;
                sb.Append(Uri.EscapeDataString(value));
                position = match.Index + match.Length;
            }
            sb.Append(template, position, template.Length - position);
            return sb.ToString();
        }

        /// <summary>Whether <paramref name="literal"/>, written at <paramref name="writtenSoFar"/>, holds a "/" after the leading one.</summary>
        private static bool EndsFirstSegment(int writtenSoFar, string literal)
        {
            var from = writtenSoFar == 0 && literal.StartsWith('/') ? 1 : 0;
            return literal.IndexOf('/', from) >= 0;
        }

        /// <summary>
        /// The server copy of the playground's <c>checkGatewayPath</c> (<c>client/app/modules/data/data-gateway/rest/path-guard.ts</c>):
        /// the same rules in the same order, with the same refusal names. Null when <paramref name="path"/> may be sent.
        /// </summary>
        /// <param name="path">The filled path, without a query string.</param>
        /// <param name="gatewayUri">The gateway base, <c>{public API base}/data/v4/gateway</c>.</param>
        internal static string? CheckPath(string path, Uri gatewayUri)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith('/')) return "not-relative";
            if (path.Contains('\\', StringComparison.Ordinal)) return "backslash";
            if (path.Any(IsControlOrSpace)) return "control-or-space";
            if (path.Contains('?', StringComparison.Ordinal) || path.Contains('#', StringComparison.Ordinal)) return "query-or-fragment";
            if (path.Contains("//", StringComparison.Ordinal)) return "double-slash";

            var segments = path.Split('/')[1..];
            foreach (var segment in segments.Where(s => s.Length > 0))
            {
                var decoded = TryDecode(segment);
                if (decoded is null) return "bad-escape";
                if (decoded is "." or "..") return "dot-segment";
            }

            // Decoded, as the gateway routes it: "/E%3AdeleteMany" is "/E:deleteMany". The loop proved it decodes.
            var first = TryDecode(segments[0]) ?? string.Empty;
            if (first.Contains(':', StringComparison.Ordinal) && !_customMethod.IsMatch(first)) return "scheme";

            var gatewayBase = gatewayUri.AbsoluteUri.TrimEnd('/');
            try
            {
                if (!new Uri(gatewayBase + path).AbsoluteUri.StartsWith(gatewayBase + "/", StringComparison.Ordinal))
                    return "escapes-base";
            }
            catch (UriFormatException)
            {
                return "escapes-base";
            }
            return null;
        }

        /// <summary>
        /// JavaScript's <c>/[\s\u0000-\u001f\u007f]/</c>. Its <c>\s</c> also covers U+FEFF, which .NET does not call white
        /// space, and leaves out U+0085, which .NET does.
        /// </summary>
        private static bool IsControlOrSpace(char c)
            => (char.IsWhiteSpace(c) && c != '\u0085') || c <= '\u001f' || c == '\u007f' || c == '\uFEFF';

        /// <summary>
        /// <c>decodeURIComponent</c>: every <c>%</c> starts two hex digits and the escapes decode as UTF-8; otherwise null.
        /// </summary>
        private static string? TryDecode(string segment)
        {
            if (!segment.Contains('%', StringComparison.Ordinal)) return segment;

            var bytes = new List<byte>(segment.Length);
            var i = 0;
            while (i < segment.Length)
            {
                if (segment[i] != '%')
                {
                    var next = segment.IndexOf('%', i);
                    var end = next < 0 ? segment.Length : next;
                    bytes.AddRange(Encoding.UTF8.GetBytes(segment[i..end]));
                    i = end;
                    continue;
                }

                if (i + 2 >= segment.Length || !Uri.IsHexDigit(segment[i + 1]) || !Uri.IsHexDigit(segment[i + 2]))
                    return null;
                bytes.Add(Convert.ToByte(segment.Substring(i + 1, 2), 16));
                i += 3;
            }

            try
            {
                return _strictUtf8.GetString(bytes.ToArray());
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
        }

        /// <summary>
        /// <c>name=value</c> pairs, each side resolved for the item and percent-encoded, joined with <c>&amp;</c> in stored
        /// order. A row whose name resolves to "" is dropped. Duplicate names are kept; the gateway refuses them.
        /// </summary>
        internal static string BuildQuery(IEnumerable<KeyValuePair<string, string>>? rows, Func<string, string?> resolve)
        {
            if (rows is null) return string.Empty;
            var pairs = new List<string>();
            foreach (var (key, value) in rows)
            {
                var name = resolve(key ?? string.Empty) ?? string.Empty;
                if (name.Length == 0) continue;
                pairs.Add($"{Uri.EscapeDataString(name)}={Uri.EscapeDataString(resolve(value ?? string.Empty) ?? string.Empty)}");
            }
            return string.Join("&", pairs);
        }

        /// <summary>
        /// A 2xx body as the output: blank gives <c>{}</c>, a JSON object is kept as it is. Null for anything else
        /// (a JSON array or scalar, or text that is not JSON).
        /// </summary>
        internal static BsonDocument? ParseSuccessBody(string? body)
        {
            if (string.IsNullOrWhiteSpace(body)) return new BsonDocument();
            try
            {
                using var document = JsonDocument.Parse(body);
                return document.RootElement.ValueKind == JsonValueKind.Object
                    ? BsonJsonConverter.ToBsonValue(document.RootElement).AsBsonDocument
                    : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// The error output of a non-2xx answer. A JSON object body (the gateway's problem details) gives its string
        /// <c>code</c> and <c>detail</c> and its <c>errors</c>; any other body is not copied, and <c>detail</c> is the reason phrase.
        /// </summary>
        internal static BsonDocument GatewayError(int status, string? reasonPhrase, string? body)
        {
            var code = string.Empty;
            string? detail = null;
            BsonValue? errors = null;

            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    using var document = JsonDocument.Parse(body);
                    var root = document.RootElement;
                    if (root.ValueKind == JsonValueKind.Object)
                    {
                        if (root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String) code = c.GetString() ?? string.Empty;
                        if (root.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String) detail = d.GetString();
                        if (root.TryGetProperty("errors", out var e) && e.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                            errors = BsonJsonConverter.ToBsonValue(e);
                    }
                }
                catch (JsonException)
                {
                    // Not JSON (an HTML or text page from a proxy): nothing is copied.
                }
            }

            detail ??= string.IsNullOrEmpty(reasonPhrase) ? status.ToString(System.Globalization.CultureInfo.InvariantCulture) : reasonPhrase;
            var message = code.Length > 0
                ? $"Data gateway returned HTTP {status} {code}: {detail}"
                : $"Data gateway returned HTTP {status}: {detail}";

            var output = new BsonDocument
            {
                { "error", true },
                { "message", message },
                { "status", status },
                { "code", code },
                { "detail", detail },
            };
            if (errors is not null) output["errors"] = errors;
            return output;
        }

        internal static BsonDocument UnsupportedMethod(string? method) => new()
        {
            { "error", true },
            { "code", UnsupportedMethodCode },
            { "message", $"The REST method '{method}' is not supported. Use GET, POST, PATCH, PUT or DELETE." },
        };

        internal static BsonDocument PathRefused(string refusal) => new()
        {
            { "error", true },
            { "code", PathRefusedCode },
            { "refusal", refusal },
            { "message", $"The REST path was refused ({refusal})." },
        };

        internal static BsonDocument InvalidJsonBody(string message) => new()
        {
            { "error", true },
            { "code", InvalidJsonBodyCode },
            { "message", message },
        };

        internal static BsonDocument UnexpectedResponse() => new()
        {
            { "error", true },
            { "code", UnexpectedResponseCode },
            { "message", "The data gateway returned a response that is not a JSON object." },
        };
    }
}
