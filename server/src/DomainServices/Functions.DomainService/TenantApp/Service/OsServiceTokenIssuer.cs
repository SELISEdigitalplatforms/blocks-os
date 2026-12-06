using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>One public key of the JWKS (RSA, public parameters only).</summary>
    public sealed record OsJsonWebKey(string Kty, string Use, string Alg, string Kid, string N, string E);

    /// <summary>The key set the blocks-functions service reads (read from the Blocks Redis key fnsys:os-jwks).</summary>
    public sealed record OsJsonWebKeySet(IReadOnlyList<OsJsonWebKey> Keys);

    /// <summary>Signs the bearer JWTs OS sends to the blocks-functions service and publishes the public key.</summary>
    public interface IOsServiceTokenIssuer
    {
        /// <summary>A token (5 minutes) with <c>sub</c> = the user who asked (the service's audit actor).</summary>
        string Issue(string? subject);

        OsJsonWebKeySet Jwks();
    }

    /// <inheritdoc cref="IOsServiceTokenIssuer"/>
    public sealed class OsServiceTokenIssuer : IOsServiceTokenIssuer, IDisposable
    {
        private static readonly TimeSpan Life = TimeSpan.FromMinutes(5);
        private readonly FunctionAppOptions.ServiceOptions _options;
        private readonly Lazy<(RSA Key, string Kid)> _key;
        private static readonly JsonWebTokenHandler Handler = new();

        public OsServiceTokenIssuer(IOptions<FunctionAppOptions> options)
        {
            _options = options.Value.Service;
            _key = new Lazy<(RSA, string)>(Load);
        }

        public string Issue(string? subject)
        {
            var (key, kid) = _key.Value;
            var now = DateTime.UtcNow;
            var claims = new List<Claim> { new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")) };
            claims.Add(new Claim(JwtRegisteredClaimNames.Sub, string.IsNullOrEmpty(subject) ? "blocks-os" : subject));
            return Handler.CreateToken(new SecurityTokenDescriptor
            {
                Issuer = _options.Issuer,
                Audience = _options.Audience,
                Subject = new ClaimsIdentity(claims),
                IssuedAt = now,
                NotBefore = now,
                Expires = now + Life,
                SigningCredentials = new SigningCredentials(new RsaSecurityKey(key) { KeyId = kid }, SecurityAlgorithms.RsaSha256),
            });
        }

        public OsJsonWebKeySet Jwks()
        {
            var (key, kid) = _key.Value;
            var parameters = key.ExportParameters(includePrivateParameters: false);
            return new OsJsonWebKeySet([new OsJsonWebKey("RSA", "sig", SecurityAlgorithms.RsaSha256, kid,
                Base64UrlEncoder.Encode(parameters.Modulus), Base64UrlEncoder.Encode(parameters.Exponent))]);
        }

        private (RSA, string) Load()
        {
            if (string.IsNullOrWhiteSpace(_options.SigningKeyPem))
                throw FunctionAppException.Unavailable("The function app signing key is not configured.");
            var rsa = RSA.Create();
            rsa.ImportFromPem(_options.SigningKeyPem);
            var kid = Base64UrlEncoder.Encode(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo()))[..16];
            return (rsa, kid);
        }

        public void Dispose()
        {
            if (_key.IsValueCreated) _key.Value.Key.Dispose();
        }
    }
}
