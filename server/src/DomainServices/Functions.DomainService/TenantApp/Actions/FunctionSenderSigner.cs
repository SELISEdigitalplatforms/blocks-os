using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.Actions
{
    /// <summary>
    /// Signs what a tenant pod must be able to trust but cannot make itself (blocks-functions contracts delegation.ts):
    /// the sender context of an inbox item next to its delegation grant, and the send depth (<c>fn.hop</c>) a workflow
    /// Function step passes on. The key is the sender key (EC P-256), shared only with the blocks-functions service
    /// (its <c>FunctionsSenderSigningKey</c>); pods hold only the public key. No key = nothing is signed: background runs
    /// get no user and steps pass no depth, as before.
    /// </summary>
    public interface IFunctionSenderSigner
    {
        bool Enabled { get; }

        /// <summary>Signature of <paramref name="sender"/> (the exact JSON text) for this tenant and grant; null without a key.</summary>
        string? SignSender(string tenantId, string grant, string sender);

        /// <summary>Signature of a send depth for this tenant; null without a key.</summary>
        string? SignHop(string tenantId, int hop);
    }

    /// <inheritdoc cref="IFunctionSenderSigner"/>
    public sealed class FunctionSenderSigner : IFunctionSenderSigner, IDisposable
    {
        /// <summary>Configuration key of the sender key (PKCS#8 PEM).</summary>
        public const string KeySetting = "Functions:App:SenderSigningKey";

        private readonly ECDsa? _key;

        public FunctionSenderSigner(IConfiguration configuration, ILogger<FunctionSenderSigner> logger)
        {
            ArgumentNullException.ThrowIfNull(configuration);
            var pem = configuration[KeySetting];
            if (string.IsNullOrWhiteSpace(pem))
            {
                logger.LogWarning("No {Setting}: background function runs get no user and workflow steps pass no send depth", KeySetting);
                return;
            }
            _key = Load(pem.Replace("\\n", "\n", StringComparison.Ordinal));
        }

        internal FunctionSenderSigner(ECDsa? key) => _key = key;

        public bool Enabled => _key is not null;

        /// <summary>The input the pods check (contracts delegation.ts <c>senderSignInput</c>).</summary>
        public static string SenderInput(string tenantId, string grant, string sender) => $"blocks-fn-sender/v1|{tenantId}|{grant}|{sender}";

        /// <summary>The input the pods check (contracts delegation.ts <c>hopSignInput</c>).</summary>
        public static string HopInput(string tenantId, int hop) => string.Create(CultureInfo.InvariantCulture, $"blocks-fn-hop/v1|{tenantId}|{hop}");

        public string? SignSender(string tenantId, string grant, string sender) => Sign(SenderInput(tenantId, grant, sender));

        public string? SignHop(string tenantId, int hop) => Sign(HopInput(tenantId, hop));

        // IEEE P1363 (r||s), the .NET default and what the pods verify (Node `dsaEncoding: 'ieee-p1363'`).
        private string? Sign(string input) => _key is null ? null : Convert.ToBase64String(_key.SignData(Encoding.UTF8.GetBytes(input), HashAlgorithmName.SHA256));

        /// <summary>A wrong key stops the start: a typo must not turn every user off without a word.</summary>
        private static ECDsa Load(string pem)
        {
            var key = ECDsa.Create();
            try
            {
                key.ImportFromPem(pem);
                if (key.KeySize != 256 || key.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
                    throw new InvalidOperationException($"{KeySetting} must be an EC P-256 private key.");
                return key;
            }
            catch (Exception ex) when (ex is ArgumentException or CryptographicException)
            {
                key.Dispose();
                throw new InvalidOperationException($"{KeySetting} must be an EC P-256 private key (PKCS#8 PEM).", ex);
            }
        }

        public void Dispose() => _key?.Dispose();
    }
}
