using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Functions.DomainService.Nodes
{
    /// <summary>
    /// The signature between an old (v1/v2) workflow function step and a migrated old function (the migration shim,
    /// <c>lib/migrated/classic.ts</c>). The key is per project: tenant config <see cref="KeyConfig"/>, a reserved key users
    /// never see or change, made once by the server when the migration tool asks (<c>POST settings/classic-workflow-key</c>). The call is signed over version, project, function, time, nonce, execution and the body hash, so
    /// an outside caller cannot make a plain HTTP call look like a workflow step; the answer is signed over the nonce and
    /// its body hash, so the step knows it is the shim answering. The key is never logged.
    /// </summary>
    public static class ClassicWorkflowSignature
    {
        public const string KeyConfig = "classic.workflowKey";
        public const string CallHeader = "x-blocks-classic-call";
        public const string TimeHeader = "x-blocks-classic-ts";
        public const string NonceHeader = "x-blocks-classic-nonce";
        public const string ExecutionHeader = "x-blocks-classic-exec";
        public const string SignatureHeader = "x-blocks-classic-sig";
        public const string Version = "v1";
        private const int MinKeyBytes = 32;

        /// <summary>The project's key, or null when the project has none (its old functions were not migrated) or it is not valid.</summary>
        public static byte[]? KeyOf(IReadOnlyDictionary<string, string>? config)
        {
            if (config is null || !config.TryGetValue(KeyConfig, out var text) || string.IsNullOrEmpty(text)) return null;
            if (text.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))) return null;
            try
            {
                var key = FromBase64Url(text);
                return key.Length >= MinKeyBytes ? key : null;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        /// <summary>A new random key as stored in the config (base64url, 32 bytes).</summary>
        public static string NewKeyText() => ToBase64Url(RandomNumberGenerator.GetBytes(MinKeyBytes));

        /// <summary>The headers of one signed call.</summary>
        public static Dictionary<string, string> CallHeaders(byte[] key, string tenantId, string functionId, string executionId, string body, DateTimeOffset now, string nonce)
        {
            ArgumentNullException.ThrowIfNull(key);
            var ts = now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            var text = string.Join('\n', Version, tenantId, functionId, ts, nonce, executionId, Sha256Hex(body));
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [CallHeader] = Version,
                [TimeHeader] = ts,
                [NonceHeader] = nonce,
                [ExecutionHeader] = executionId,
                [SignatureHeader] = Sign(key, text),
            };
        }

        /// <summary>True when the answer carries the shim's signature for this nonce and body.</summary>
        public static bool IsSignedAnswer(byte[] key, string nonce, string body, string? signature)
        {
            ArgumentNullException.ThrowIfNull(key);
            if (string.IsNullOrEmpty(signature)) return false;
            var expected = Encoding.ASCII.GetBytes(Sign(key, string.Join('\n', Version + "-answer", nonce, Sha256Hex(body))));
            var given = Encoding.ASCII.GetBytes(signature);
            return CryptographicOperations.FixedTimeEquals(expected, given);
        }

        private static string Sign(byte[] key, string text)
            => ToBase64Url(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text)));

        private static string Sha256Hex(string text)
            => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty)));

        private static string ToBase64Url(byte[] bytes)
            => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static byte[] FromBase64Url(string text)
        {
            var padded = text.Replace('-', '+').Replace('_', '/');
            padded += (padded.Length % 4) switch { 2 => "==", 3 => "=", 0 => string.Empty, _ => throw new FormatException("bad length") };
            return Convert.FromBase64String(padded);
        }
    }
}
