using Blocks.Genesis;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Options;

namespace Functions.DomainService.TenantApp.Runtime
{
    /// <summary>Builds the bootstrap answer of one tenant: its data, config, tenant-scoped logins and the Blocks API allow list.</summary>
    public interface IBootstrapComposer
    {
        Task<BootstrapResponse> ComposeAsync(FunctionAppTenantEntity tenant, RuntimeSession session, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IBootstrapComposer"/>
    public sealed class BootstrapComposer : IBootstrapComposer
    {
        private readonly ITenants _tenants;
        private readonly ITenantJwtReader _jwt;
        private readonly ITenantLoginService _logins;
        private readonly FunctionAppOptions _options;

        public BootstrapComposer(ITenants tenants, ITenantJwtReader jwt, ITenantLoginService logins, IOptions<FunctionAppOptions> options)
        {
            _tenants = tenants;
            _jwt = jwt;
            _logins = logins;
            _options = options.Value;
        }

        public async Task<BootstrapResponse> ComposeAsync(FunctionAppTenantEntity tenant, RuntimeSession session, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(_options.Redis.Url))
                throw FunctionAppException.Unavailable("The function app Redis is not configured.");

            var project = _tenants.GetTenantByID(tenant.TenantId)
                ?? throw FunctionAppException.Unauthorized();
            var jwt = await _jwt.ReadAsync(tenant.TenantId, cancellationToken);
            var logins = await _logins.GetOrIssueAsync(tenant.TenantId, cancellationToken);

            return new BootstrapResponse
            {
                SessionToken = session.Token,
                ExpiresAt = session.ExpiresAt,
                Tenant = new TenantInfo
                {
                    TenantId = tenant.TenantId,
                    Version = tenant.Version,
                    IsDisabled = project.IsDisabled,
                    Environment = project.Environment ?? string.Empty,
                    AllowedOrigins = AllowedOrigins(project),
                    Jwt = jwt,
                    PausedFunctions = [.. tenant.PausedFunctions],
                },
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
            return new BlocksApiConfig
            {
                BaseUrl = _options.Blocks.BaseUrl,
                Endpoints = [.. _options.Blocks.Endpoints.Take(200).Select(e => new BlocksApiEndpoint { Name = e.Name, Method = e.Method, Path = e.Path })],
            };
        }
    }
}
