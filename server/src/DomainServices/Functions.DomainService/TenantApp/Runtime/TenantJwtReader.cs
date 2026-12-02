using System.Security.Cryptography.X509Certificates;
using Blocks.Genesis;

namespace Functions.DomainService.TenantApp.Runtime
{
    /// <summary>How a tenant's user tokens are verified: issuer, audiences and the public key only (never the private key or salt).</summary>
    public interface ITenantJwtReader
    {
        Task<TenantJwt> ReadAsync(string tenantId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="ITenantJwtReader"/>
    /// <remarks>The certificate comes through Genesis (the same cached load the token check uses).</remarks>
    public sealed class TenantJwtReader : ITenantJwtReader
    {
        private readonly ITenants _tenants;
        private readonly ICacheClient _cache;
        private readonly IHttpClientFactory _http;

        public TenantJwtReader(ITenants tenants, ICacheClient cache, IHttpClientFactory http)
        {
            _tenants = tenants;
            _cache = cache;
            _http = http;
        }

        public async Task<TenantJwt> ReadAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            var parameters = _tenants.GetTenantTokenValidationParameter(tenantId)
                ?? throw FunctionAppException.Unavailable("The project has no token settings.");
            using var certificate = await JwtBearerAuthenticationExtension.GetCertificateAsync(tenantId, _tenants, _cache.CacheDatabase(), _http)
                ?? throw FunctionAppException.Unavailable("The project's public certificate cannot be read.");
            using var key = certificate.GetRSAPublicKey()
                ?? throw FunctionAppException.Unavailable("The project's certificate has no RSA key.");
            return new TenantJwt
            {
                Issuer = parameters.Issuer,
                Audiences = [.. parameters.Audiences],
                PublicKeyPem = key.ExportSubjectPublicKeyInfoPem(),
            };
        }
    }
}
