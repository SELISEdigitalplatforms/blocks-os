using Blocks.Genesis.Entities.Data;

namespace DomainService.Configuration
{
    /// <summary>
    /// The configuration <see cref="StorageSettings.ToConfiguration"/> hands to the storage providers: the Genesis entity
    /// plus the settings it has no field for. In memory only, never stored.
    /// </summary>
    internal sealed class ResolvedStorageConfiguration : StorageConfiguration
    {
        public string? HostKeyFingerprint { get; init; }
    }

    /// <summary>Compares an SFTP server's host key with the fingerprints a configuration expects.</summary>
    internal static class SftpHostKey
    {
        private const string Prefix = "SHA256:";
        private static readonly char[] _separators = [',', ' ', '\t', '\r', '\n'];

        /// <summary>
        /// True when no fingerprint is configured, or when <paramref name="presentedSha256"/> (Base64, with or without the
        /// <c>SHA256:</c> prefix and padding) is one of <paramref name="expected"/>, a comma-separated list.
        /// </summary>
        public static bool IsTrusted(string? expected, string? presentedSha256)
        {
            if (string.IsNullOrWhiteSpace(expected))
                return true;
            var presented = Normalize(presentedSha256 ?? string.Empty);
            return presented.Length > 0
                && expected.Split(_separators, StringSplitOptions.RemoveEmptyEntries)
                    .Any(fingerprint => string.Equals(Normalize(fingerprint), presented, StringComparison.Ordinal));
        }

        private static string Normalize(string fingerprint)
        {
            var value = fingerprint.Trim();
            if (value.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
                value = value[Prefix.Length..];
            return value.TrimEnd('=');
        }
    }
}
