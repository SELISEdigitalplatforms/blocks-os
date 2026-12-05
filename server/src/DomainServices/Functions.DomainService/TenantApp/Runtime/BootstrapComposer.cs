using Blocks.Genesis;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Tenants;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Functions.DomainService.TenantApp.Runtime
{
    /// <summary>Builds the bootstrap answer of one tenant: its data, config, tenant-scoped logins, the Blocks API and cookie sign-in settings.</summary>
    public interface IBootstrapComposer
    {
        Task<BootstrapResponse> ComposeAsync(FunctionAppTenantEntity tenant, RuntimeSession session, CancellationToken cancellationToken = default);

        /// <summary>The tenant's snapshot for the blocks-functions service: no logins, no session, plus the allowed secret names.</summary>
        Task<TenantSnapshot> ComposeSnapshotAsync(FunctionAppTenantEntity tenant, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IBootstrapComposer"/>
    public sealed partial class BootstrapComposer : IBootstrapComposer
    {
        private readonly ITenants _tenants;
        private readonly ITenantJwtReader _jwt;
        private readonly ITenantLoginService _logins;
        private readonly FunctionAppOptions _options;
        private readonly ILogger<BootstrapComposer> _logger;
        private readonly string? _rootTenantId;

        public BootstrapComposer(ITenants tenants, ITenantJwtReader jwt, ITenantLoginService logins, IOptions<FunctionAppOptions> options, ILogger<BootstrapComposer> logger, IConfiguration configuration)
        {
            _tenants = tenants;
            _jwt = jwt;
            _logins = logins;
            _options = options.Value;
            _logger = logger;
            _rootTenantId = configuration["RootTenantId"];
        }

        /// <summary>A cookie name (RFC 6265 token), at most 128 characters.</summary>
        [GeneratedRegex("^[A-Za-z0-9!#$%&'*+.^_`|~-]{1,128}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex CookieNamePattern();

        public async Task<BootstrapResponse> ComposeAsync(FunctionAppTenantEntity tenant, RuntimeSession session, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(_options.Redis.Url))
                throw FunctionAppException.Unavailable("The function app Redis is not configured.");

            var project = _tenants.GetTenantByID(tenant.TenantId)
                ?? throw FunctionAppException.Unauthorized();
            var info = await TenantInfoAsync(tenant, project, cancellationToken);
            var logins = await _logins.GetOrIssueAsync(tenant.TenantId, cancellationToken);

            return new BootstrapResponse
            {
                SessionToken = session.Token,
                ExpiresAt = session.ExpiresAt,
                Tenant = info,
                Config = new Dictionary<string, string>(tenant.Config, StringComparer.Ordinal),
                Redis = new RedisLogin
                {
                    Url = _options.Redis.Url,
                    Username = logins.RedisUser,
                    Password = logins.RedisPassword,
                    KeyPrefix = FunctionAppConstants.TenantKeyPrefix(tenant.TenantId),
                },
                Mongo = MongoOf(logins),
                Blocks = BlocksOf(),
                Auth = AuthOf(project),
            };
        }

        public async Task<TenantSnapshot> ComposeSnapshotAsync(FunctionAppTenantEntity tenant, CancellationToken cancellationToken = default)
        {
            var project = _tenants.GetTenantByID(tenant.TenantId)
                ?? throw FunctionAppException.NotFound("No such project.");
            return new TenantSnapshot
            {
                Tenant = await TenantInfoAsync(tenant, project, cancellationToken),
                Config = new Dictionary<string, string>(tenant.Config, StringComparer.Ordinal),
                Blocks = BlocksOf(),
                Auth = AuthOf(project),
                SecretNames = [.. tenant.SecretNames],
            };
        }

        private async Task<TenantInfo> TenantInfoAsync(FunctionAppTenantEntity tenant, Tenant project, CancellationToken cancellationToken)
        {
            var jwt = await _jwt.ReadAsync(tenant.TenantId, cancellationToken);
            return new TenantInfo
            {
                TenantId = tenant.TenantId,
                Version = tenant.Version,
                IsDisabled = project.IsDisabled,
                Environment = project.Environment ?? string.Empty,
                AllowedOrigins = AllowedOrigins(project),
                Jwt = jwt,
                RootJwt = await RootJwtAsync(tenant.TenantId, cancellationToken),
                PausedFunctions = [.. tenant.PausedFunctions],
                WebSocketsEnabled = tenant.WebSocketsEnabled,
            };
        }

        /// <summary>The root tenant's key (root impersonation); left out when the root tenant is unknown or its key cannot be read.</summary>
        private async Task<RootJwt?> RootJwtAsync(string tenantId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(_rootTenantId) || string.Equals(_rootTenantId, tenantId, StringComparison.Ordinal))
                return null;
            try
            {
                var root = await _jwt.ReadAsync(_rootTenantId, cancellationToken);
                return new RootJwt { TenantId = _rootTenantId, Issuer = root.Issuer, Audiences = root.Audiences, PublicKeyPem = root.PublicKeyPem };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Function app: the root tenant key could not be read; root impersonation is off for tenant {TenantId}", tenantId);
                return null;
            }
        }

        /// <summary>
        /// Cookie sign-in of browser callers (like Genesis TokenHelper.GetTokenFromCookie): the tenant's third-party
        /// cookie name (left out when it is not a valid cookie name) and its application domains ("*" skipped).
        /// </summary>
        private BootstrapAuth? AuthOf(Tenant project)
        {
            var origins = (project.Applications ?? [])
                .Select(a => a.Domain?.Trim() ?? string.Empty)
                .Where(d => d.Length > 0 && d != "*")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var cookieKey = project.ThirdPartyJwtTokenParameters?.CookieKey?.Trim();
            if (!string.IsNullOrEmpty(cookieKey) && !CookieNamePattern().IsMatch(cookieKey))
            {
                _logger.LogWarning("Function app bootstrap of tenant {TenantId}: third-party cookie key is not a valid cookie name; left out", project.TenantId);
                cookieKey = null;
            }
            if (string.IsNullOrEmpty(cookieKey) && origins.Count == 0) return null;
            return new BootstrapAuth
            {
                ThirdPartyCookieKey = string.IsNullOrEmpty(cookieKey) ? null : cookieKey,
                AllowedOrigins = origins.Count == 0 ? null : origins,
            };
        }

        private static IReadOnlyList<string> AllowedOrigins(Tenant project)
            => [.. (project.Applications ?? [])
                .Where(a => !string.IsNullOrWhiteSpace(a.Domain))
                .Select(a => a.Domain.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? a.Domain : "https://" + a.Domain)
                .Distinct(StringComparer.OrdinalIgnoreCase)];

        private MongoLogin? MongoOf(TenantLogins logins)
        {
            if (string.IsNullOrWhiteSpace(_options.Mongo.Url) || logins.MongoUser is null || logins.MongoPassword is null || logins.MongoDatabase is null)
                return null;
            return new MongoLogin { Url = _options.Mongo.Url, Username = logins.MongoUser, Password = logins.MongoPassword, Database = logins.MongoDatabase };
        }

        private BlocksApiConfig? BlocksOf()
        {
            if (string.IsNullOrWhiteSpace(_options.Blocks.BaseUrl)) return null;
            return new BlocksApiConfig { BaseUrl = _options.Blocks.BaseUrl };
        }
    }
}
