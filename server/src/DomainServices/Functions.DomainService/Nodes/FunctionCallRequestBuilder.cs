using System.Text.RegularExpressions;

namespace Functions.DomainService.Nodes
{
    /// <summary>A setting of the function step that cannot be used. Nothing is sent; the step fails with this message.</summary>
    public sealed class FunctionCallSetupException(string message) : Exception(message);

    /// <summary>Method and path of a call (the part after <c>/fn/v4</c>, already URL-encoded).</summary>
    public sealed record FunctionCallTarget(string Method, string Path);

    /// <summary>
    /// Builds the parts of a workflow function call from the step's filled-in settings: target (by id or by route),
    /// query, extra headers and the wait time. Pure: it only checks and formats. The Gateway URL and the
    /// <c>x-blocks-key</c> header come from the engine, never from these settings.
    /// </summary>
    public static partial class FunctionCallRequestBuilder
    {
        public const string BodyFromItem = "item";
        public const string BodyFromExpression = "expression";
        public const string NoBody = "none";
        public const int DefaultTimeoutSeconds = 60;
        public const int MaxTimeoutSeconds = 120;
        /// <summary>Path of the Function App Gateway on the public API host (the edge maps it to the Gateway's <c>/api/fn</c>).</summary>
        public const string ApiPrefix = "/fn/v4";
        public const string KeyHeader = "x-blocks-key";
        public const string AuthorizationHeader = "Authorization";
        public const string ContentTypeHeader = "Content-Type";
        private const char PathSeparator = '/';

        private static readonly HashSet<string> Methods = new(StringComparer.Ordinal) { "GET", "POST", "PUT", "PATCH", "DELETE", "HEAD" };

        // Set by Blocks (the project key and the caller's token): never taken from the step.
        private static readonly HashSet<string> BlocksHeaders = new(StringComparer.OrdinalIgnoreCase) { KeyHeader, AuthorizationHeader };

        // Hop-by-hop, framing, cookies, the browser headers (a step must not trigger the Gateway's browser Origin check,
        // which answers 406) and the platform's own x-fn-* headers.
        private static readonly HashSet<string> RefusedHeaders = new(StringComparer.OrdinalIgnoreCase)
        {
            "cookie", "host", "content-length", "content-encoding", "transfer-encoding", "connection", "upgrade", "te",
            "trailer", "keep-alive", "expect", "proxy-authorization", "proxy-connection", "origin", "referer",
        };

        [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,62}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex FunctionId();

        [GeneratedRegex("^/[A-Za-z0-9._~:*/-]{0,255}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex RoutePath();

        [GeneratedRegex("^[A-Za-z0-9!#$%&'*+.^_`|~-]{1,128}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex HeaderName();

        /// <summary>The wait time in seconds: the default when not set, else 1 to <see cref="MaxTimeoutSeconds"/>.</summary>
        public static int TimeoutOf(int? seconds)
        {
            if (seconds is null) return DefaultTimeoutSeconds;
            if (seconds < 1 || seconds > MaxTimeoutSeconds)
                throw new FunctionCallSetupException($"\"Wait up to\" must be 1 to {MaxTimeoutSeconds} seconds.");
            return seconds.Value;
        }

        /// <summary>
        /// By route (<c>"GET /orders/:id"</c>): the route's method and its path with the <c>:name</c> and <c>*</c> parts filled.
        /// By id (no route): <paramref name="method"/> on <c>/&lt;functionId&gt;</c>.
        /// </summary>
        public static FunctionCallTarget Target(string? functionId, string? route, string? method, IReadOnlyDictionary<string, string> pathValues)
        {
            ArgumentNullException.ThrowIfNull(pathValues);
            if (string.IsNullOrWhiteSpace(functionId)) throw new FunctionCallSetupException("Pick the function to call.");
            if (!IsMatch(FunctionId(), functionId)) throw new FunctionCallSetupException($"'{functionId}' is not a function id.");
            if (string.IsNullOrWhiteSpace(route)) return new FunctionCallTarget(MethodOf(method), PathSeparator + functionId);

            var parts = route.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !IsMatch(RoutePath(), parts[1]))
                throw new FunctionCallSetupException("The route is not valid. Pick one of the function's routes again.");
            return new FunctionCallTarget(MethodOf(parts[0]), FillPath(parts[1], pathValues));
        }

        /// <summary>The query string (with a leading <c>?</c>), or empty; rows without a name are skipped.</summary>
        public static string Query(IReadOnlyDictionary<string, string> query)
        {
            ArgumentNullException.ThrowIfNull(query);
            var pairs = query.Where(p => !string.IsNullOrWhiteSpace(p.Key))
                .Select(p => Uri.EscapeDataString(p.Key.Trim()) + "=" + Uri.EscapeDataString(p.Value ?? string.Empty))
                .ToList();
            return pairs.Count == 0 ? string.Empty : "?" + string.Join("&", pairs);
        }

        /// <summary>The extra headers to send. Refuses the headers Blocks sets itself and platform / framing headers.</summary>
        public static Dictionary<string, string> Headers(IReadOnlyDictionary<string, string> headers)
        {
            ArgumentNullException.ThrowIfNull(headers);
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (rawName, rawValue) in headers)
            {
                if (string.IsNullOrWhiteSpace(rawName)) continue;
                var name = rawName.Trim();
                if (BlocksHeaders.Contains(name))
                    throw new FunctionCallSetupException($"The header {name} is set by Blocks. Remove it from the step.");
                if (!IsMatch(HeaderName(), name) || RefusedHeaders.Contains(name)
                    || name.StartsWith("x-fn-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("sec-fetch-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("proxy-", StringComparison.OrdinalIgnoreCase))
                    throw new FunctionCallSetupException($"The header {name} cannot be sent from a workflow. Remove it from the step.");
                var value = rawValue ?? string.Empty;
                if (value.Contains('\r') || value.Contains('\n'))
                    throw new FunctionCallSetupException($"The value of the header {name} cannot hold a line break.");
                result[name] = value;
            }
            return result;
        }

        /// <summary>The full URL: the public API host (config, not user input) + <c>/fn/v4</c> + path + query.</summary>
        public static Uri Url(string? baseUrl, FunctionCallTarget target, string query)
        {
            ArgumentNullException.ThrowIfNull(target);
            if (string.IsNullOrWhiteSpace(baseUrl)
                || !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var root)
                || (root.Scheme != Uri.UriSchemeHttp && root.Scheme != Uri.UriSchemeHttps))
                throw new FunctionCallSetupException("Function calls are not set up in this environment (no Function App address). Ask your Blocks administrator.");
            return new Uri(root.GetLeftPart(UriPartial.Authority) + ApiPrefix + target.Path + query, UriKind.Absolute);
        }

        /// <summary>Whether a body is sent: never for GET and HEAD, never in "none" mode.</summary>
        public static bool SendsBody(string method, string? inputMode)
            => method is not ("GET" or "HEAD") && !string.Equals(inputMode, NoBody, StringComparison.OrdinalIgnoreCase);

        private static string MethodOf(string? method)
        {
            var value = string.IsNullOrWhiteSpace(method) ? "POST" : method.Trim().ToUpperInvariant();
            return Methods.Contains(value) ? value : throw new FunctionCallSetupException($"{method} is not a method a function can be called with.");
        }

        private static string FillPath(string pattern, IReadOnlyDictionary<string, string> values)
        {
            var segments = pattern.Split(PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(segment =>
            {
                if (segment == "*") return string.Join(PathSeparator, ValueOf("*", values, allowEmpty: true).Split(PathSeparator).Select(Escape));
                if (segment.StartsWith(':')) return Escape(ValueOf(segment[1..], values, allowEmpty: false));
                if (segment is "." or "..") throw new FunctionCallSetupException("The route is not valid. Pick one of the function's routes again.");
                return segment;
            });
            return PathSeparator + string.Join(PathSeparator, segments);
        }

        private static string ValueOf(string name, IReadOnlyDictionary<string, string> values, bool allowEmpty)
        {
            var value = values.TryGetValue(name, out var found) ? found ?? string.Empty : string.Empty;
            if (value.Length == 0 && !allowEmpty) throw new FunctionCallSetupException($"Fill in the path value \"{name}\".");
            return value;
        }

        private static string Escape(string part)
        {
            // "." and ".." would be removed from the URL and change the path, so they are refused.
            if (part is "." or "..") throw new FunctionCallSetupException("A path value cannot be \".\" or \"..\".");
            return Uri.EscapeDataString(part);
        }

        private static bool IsMatch(Regex regex, string text)
        {
            try
            {
                return regex.IsMatch(text);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
    }
}
