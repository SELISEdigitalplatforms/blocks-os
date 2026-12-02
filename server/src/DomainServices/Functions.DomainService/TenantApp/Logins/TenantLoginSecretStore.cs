using Blocks.Genesis;
using Blocks.Secrets;
using Functions.DomainService.Utils;
using Microsoft.Extensions.DependencyInjection;

namespace Functions.DomainService.TenantApp.Logins
{
    /// <summary>
    /// Keeps the passwords of the tenant-scoped logins in the tenant's secret store (values in the vault, as every
    /// OS secret). Only the names below ever appear in logs.
    /// </summary>
    public interface ITenantLoginSecretStore
    {
        Task<string?> GetAsync(string tenantId, string name, CancellationToken cancellationToken = default);
        Task SetAsync(string tenantId, string name, string value, CancellationToken cancellationToken = default);
    }

    /// <summary>Secret names of the tenant logins.</summary>
    public static class TenantLoginSecretNames
    {
        public const string RedisLogin = "fn-app-redis-password";
        public const string MongoLogin = "fn-app-mongo-password";
        public const string Tag = "function-app";
    }

    /// <inheritdoc cref="ITenantLoginSecretStore"/>
    public sealed class TenantLoginSecretStore : ITenantLoginSecretStore
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ITenants _tenants;

        public TenantLoginSecretStore(IServiceScopeFactory scopes, ITenants tenants)
        {
            _scopes = scopes;
            _tenants = tenants;
        }

        public async Task<string?> GetAsync(string tenantId, string name, CancellationToken cancellationToken = default)
        {
            using var context = FunctionAppSystemContext.Enter(_tenants, tenantId);
            using var scope = _scopes.CreateScope();
            var secrets = scope.ServiceProvider.GetRequiredService<ISecretService>();
            var ids = await FunctionSecretNameLookup.FindExactIdsAsync(secrets, name, cancellationToken);
            if (ids.Count == 0) return null;
            return await secrets.GetValueAsync(ids[0], cancellationToken);
        }

        public async Task SetAsync(string tenantId, string name, string value, CancellationToken cancellationToken = default)
        {
            using var context = FunctionAppSystemContext.Enter(_tenants, tenantId);
            using var scope = _scopes.CreateScope();
            var secrets = scope.ServiceProvider.GetRequiredService<ISecretService>();
            var ids = await FunctionSecretNameLookup.FindExactIdsAsync(secrets, name, cancellationToken);
            if (ids.Count > 0)
            {
                await secrets.RotateAsync(ids[0], new RotateSecretRequest { Value = value }, cancellationToken);
                return;
            }

            await secrets.SetAsync(new SetSecretRequest
            {
                Name = name,
                Value = value,
                Type = SecretTypes.Service,
                Tags = [TenantLoginSecretNames.Tag],
                Description = "Tenant-scoped login of the function app pods (managed by OS; rotate from the function app settings).",
            }, cancellationToken);
        }
    }
}
