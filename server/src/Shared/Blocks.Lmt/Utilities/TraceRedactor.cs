using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Blocks.Lmt.Utilities
{
    /// <summary>
    /// Masks sensitive content in a span's free-form carriers -- the Attributes map and the
    /// Baggage map -- before they leave the backend. The trace read path projects the whole
    /// stored span document with no field whitelist, so every attribute key an instrumented
    /// service happened to set (serialised request headers, the security context, cookies)
    /// otherwise reaches the trace detail page's "Attributes" accordion verbatim.
    /// Applied at read time only -- stored trace documents are never modified.
    /// </summary>
    public static class TraceRedactor
    {
        // Substrings tested against a *normalised* key (see NormalizeKey): lower-cased with
        // '.', '-' and '_' stripped. Normalising is what makes
        // "http.request.header.Authorization", "api-key", "Api_Key" and "SecurityContext" all
        // match a single entry here.
        private static readonly string[] SensitiveKeyFragments =
        {
            "securitycontext",
            "security",
            "authorization",
            "auth",
            "cookie",
            "token",
            "apikey",
            "secret",
            "password",
            "passwd",
            "pwd",
            "credential",
            "bearer",
            // Set by our own gateway, not by the caller: cluster service, pod and address details.
            "xenvoy",
            "xoriginalfor",
            "xazure"
        };

        // The same gateway headers inside the serialised "http.headers" attribute, name kept.
        private static readonly Regex _gatewayHeaderRegex = new(
            @"(""(?:x-envoy-[^""\\]*|x-original-for|x-azure-[^""\\]*)""\s*:\s*"")(?:[^""\\]|\\.)*("")",
            RegexOptions.IgnoreCase | RegexOptions.Compiled,
            LogRedactor.MatchTimeout);

        // Genesis serialises the query string to JSON here, so a sign-in code is "code":"..." and not code=...
        // Only in this attribute: elsewhere "code" is usually an error or status code.
        private const string _queryAttribute = "http.query";

        private static readonly Regex _queryCredentialRegex = new(
            @"(""(?:code|token|code_verifier|device_code|client_assertion|id_token_hint)""\s*:\s*"")(?:[^""\\]|\\.)*("")",
            RegexOptions.IgnoreCase | RegexOptions.Compiled,
            LogRedactor.MatchTimeout);

        // The attribute the Genesis Redis client puts the full cache key in: "Key" from the .NET services, "key" from
        // the Python ones. It runs on every authenticated request in every service, and several keys end in a
        // credential: "revoked_session:<sid>" and "org_switched:<sid>" carry the IdP session id, which is the user's
        // session cookie value, and IAM caches a refresh token under the token itself.
        private const string CacheKeyAttribute = "Key";

        /// <summary>
        /// Redacts a span's Attributes map in place. A sensitive key has its whole value
        /// replaced with <see cref="LogRedactor.Placeholder"/> -- the key itself stays visible
        /// so a reader can still see that, say, a security context was attached. Any other
        /// string value goes through <see cref="LogRedactor.Redact"/>, so a token embedded in
        /// a serialised header blob is masked too. Non-string values under non-sensitive keys
        /// (numbers, booleans, nested documents) are left alone -- that is what keeps the
        /// traces list's status column, which reads "response.status.code" and
        /// "http.response.status_code", intact.
        /// </summary>
        public static void RedactAttributes(Dictionary<string, object?>? attributes)
        {
            if (attributes is null || attributes.Count == 0)
                return;

            // Snapshot the keys: the indexer assignments below mutate the dictionary, which
            // would invalidate a live enumerator.
            foreach (var key in attributes.Keys.ToArray())
            {
                if (IsSensitiveKey(key))
                {
                    attributes[key] = LogRedactor.Placeholder;
                    continue;
                }

                if (string.Equals(key, CacheKeyAttribute, StringComparison.OrdinalIgnoreCase))
                {
                    attributes[key] = MaskCacheKey(attributes[key]);
                    continue;
                }

                if (attributes[key] is string value && !string.IsNullOrEmpty(value))
                    attributes[key] = RedactValue(key, value);
            }
        }

        private static string RedactValue(string key, string value)
        {
            var masked = LogRedactor.ApplyFailClosed(value, text =>
            {
                text = _gatewayHeaderRegex.Replace(text, $"$1{LogRedactor.Placeholder}$2");
                return string.Equals(key, _queryAttribute, StringComparison.OrdinalIgnoreCase)
                    ? _queryCredentialRegex.Replace(text, $"$1{LogRedactor.Placeholder}$2")
                    : text;
            });

            return LogRedactor.Redact(masked);
        }

        /// <summary>
        /// Keeps a cache key's prefix, up to and including its last ':', which says what the key is for, and masks
        /// the rest: "revoked_session:&lt;sid&gt;" becomes "revoked_session:***REDACTED***". A key without a prefix
        /// (IAM's refresh-token key is the token itself) is masked whole.
        /// </summary>
        private static object? MaskCacheKey(object? value)
        {
            if (value is not string cacheKey)
                return value is null ? null : LogRedactor.Placeholder;

            if (cacheKey.Length == 0)
                return cacheKey;

            var cut = cacheKey.LastIndexOf(':');
            return cut < 0
                ? LogRedactor.Placeholder
                : string.Concat(cacheKey.AsSpan(0, cut + 1), LogRedactor.Placeholder);
        }

        /// <summary>
        /// Redacts a span's Baggage map in place, using the same key and value rules as
        /// <see cref="RedactAttributes"/>.
        /// </summary>
        public static void RedactBaggage(Dictionary<string, string>? baggage)
        {
            if (baggage is null || baggage.Count == 0)
                return;

            foreach (var key in baggage.Keys.ToArray())
            {
                if (IsSensitiveKey(key))
                {
                    baggage[key] = LogRedactor.Placeholder;
                    continue;
                }

                var value = baggage[key];
                if (!string.IsNullOrEmpty(value))
                    baggage[key] = LogRedactor.Redact(value);
            }
        }

        private static bool IsSensitiveKey(string? key)
        {
            if (string.IsNullOrEmpty(key))
                return false;

            var normalized = NormalizeKey(key);

            return SensitiveKeyFragments.Any(fragment =>
                normalized.Contains(fragment, StringComparison.Ordinal));
        }

        // Lower-case and drop the separators callers use interchangeably ('.', '-', '_') so a
        // single fragment list covers every spelling of the same key.
        private static string NormalizeKey(string key)
        {
            var buffer = new char[key.Length];
            var length = 0;

            foreach (var c in key)
            {
                if (c is '.' or '-' or '_')
                    continue;

                buffer[length++] = char.ToLowerInvariant(c);
            }

            return new string(buffer, 0, length);
        }
    }
}
