using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Storage.DomainService.Utilities
{
    /// <summary>
    /// The <c>signature</c> of an SFTP download link: encrypted and authenticated (AES-256-GCM), so a link that was changed
    /// in any way is refused. <c>v2.</c> + Base64Url(nonce, tag, ciphertext). Links from before have no prefix; see
    /// <c>FileManagementService.TryReadLegacyLink</c>.
    /// </summary>
    internal static class DownloadLinkToken
    {
        private const string Prefix = "v2.";
        private const int NonceSize = 12;
        private const int TagSize = 16;

        /// <summary>The configuration's key also protected the older links; this keeps the two uses apart.</summary>
        private static readonly byte[] _purpose = "blocks-storage/sftp-download-link/v2"u8.ToArray();

        public static bool IsCurrentFormat(string token) => token.StartsWith(Prefix, StringComparison.Ordinal);

        public static string Create(string content, string base64Key)
        {
            var plain = Encoding.UTF8.GetBytes(content);
            var token = new byte[NonceSize + TagSize + plain.Length];
            var nonce = token.AsSpan(0, NonceSize);
            RandomNumberGenerator.Fill(nonce);

            using var aes = new AesGcm(DeriveKey(base64Key), TagSize);
            aes.Encrypt(nonce, plain, token.AsSpan(NonceSize + TagSize), token.AsSpan(NonceSize, TagSize), _purpose);
            return Prefix + Base64Url.EncodeToString(token);
        }

        /// <summary>False for a token of another format, made with another key, or changed after it was made.</summary>
        public static bool TryRead(string token, string base64Key, out string content)
        {
            content = string.Empty;
            if (!IsCurrentFormat(token))
                return false;

            try
            {
                var bytes = Base64Url.DecodeFromChars(token.AsSpan(Prefix.Length));
                if (bytes.Length <= NonceSize + TagSize)
                    return false;

                var plain = new byte[bytes.Length - NonceSize - TagSize];
                using var aes = new AesGcm(DeriveKey(base64Key), TagSize);
                aes.Decrypt(bytes.AsSpan(0, NonceSize), bytes.AsSpan(NonceSize + TagSize), bytes.AsSpan(NonceSize, TagSize), plain, _purpose);
                content = Encoding.UTF8.GetString(plain);
                return true;
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentNullException)
            {
                return false;
            }
        }

        private static byte[] DeriveKey(string base64Key) =>
            HKDF.DeriveKey(HashAlgorithmName.SHA256, Convert.FromBase64String(base64Key), outputLength: 32, info: _purpose);
    }
}
