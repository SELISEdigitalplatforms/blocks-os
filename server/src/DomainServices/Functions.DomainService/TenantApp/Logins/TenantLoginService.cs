using System.Security.Cryptography;
using Blocks.Genesis;
using Functions.DomainService.TenantApp.Tenants;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Functions.DomainService.TenantApp.Logins
{
    /// <summary>The tenant-scoped logins handed to the pods. Never root logins, never another tenant's.</summary>
    public sealed record TenantLogins(string RedisUser, string RedisPassword, string? MongoUser, string? MongoPassword, string? MongoDatabase);

    /// <summary>Issues the tenant logins once (idempotent) and rotates them on request.</summary>
    public interface ITenantLoginService
    {
        /// <summary>The current logins; issues them the first time. Concurrent first calls issue once.</summary>
        Task<TenantLogins> GetOrIssueAsync(string tenantId, CancellationToken cancellationToken = default);

        /// <summary>New passwords for every login, then <c>logins.rotated</c>. Running pods keep their open connections.</summary>
        Task RotateAsync(string tenantId, string? actor, CancellationToken cancellationToken = default);
    }

    /// <summary>The issuers and stores <see cref="TenantLoginService"/> uses (one parameter instead of six).</summary>
    public sealed record TenantLoginParts(
        ITenantRedisLoginIssuer Redis,
        ITenantMongoLoginIssuer Mongo,
        ITenantBusRuleIssuer Bus,
        ITenantLoginSecretStore Secrets,
        IFunctionAppChangeSignals Signals);

    /// <inheritdoc cref="ITenantLoginService"/>
    public sealed class TenantLoginService : ITenantLoginService
    {
        private static readonly TimeSpan LockLife = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan LockWait = TimeSpan.FromMilliseconds(250);
        private const int LockTries = 40;

        private readonly IFunctionAppTenantRepository _tenants;
        private readonly TenantLoginParts _parts;
        private readonly ICacheClient _cache;
        private readonly ILogger<TenantLoginService> _logger;

        /// <summary>The pause while another instance issues; a test seam.</summary>
        internal Func<TimeSpan, CancellationToken, Task> Pause { get; set; } = Task.Delay;

        public TenantLoginService(IFunctionAppTenantRepository tenants, TenantLoginParts parts, ICacheClient cache, ILogger<TenantLoginService> logger)
        {
            _tenants = tenants;
            _parts = parts;
            _cache = cache;
            _logger = logger;
        }

        public static string RedisUserOf(string tenantId) => "fn-app-" + tenantId;
        public static string MongoUserOf(string tenantId) => "fn-app-" + tenantId.ToLowerInvariant();

        public async Task<TenantLogins> GetOrIssueAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            var existing = await ReadAsync(tenantId, cancellationToken);
            if (existing is not null) return existing;

            for (var attempt = 0; attempt < LockTries; attempt++)
            {
                if (await TryLockAsync(tenantId))
                {
                    try
                    {
                        return await ReadAsync(tenantId, cancellationToken) ?? await IssueAsync(tenantId, cancellationToken);
                    }
                    finally
                    {
                        await UnlockAsync(tenantId);
                    }
                }

                await Pause(LockWait, cancellationToken);
                existing = await ReadAsync(tenantId, cancellationToken);
                if (existing is not null) return existing;
            }

            throw FunctionAppException.Unavailable("The project logins are being issued; try again shortly.");
        }

        public async Task RotateAsync(string tenantId, string? actor, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            if (!await TryLockAsync(tenantId)) throw FunctionAppException.Conflict("The project logins are being changed right now.");
            try
            {
                var logins = await IssueAsync(tenantId, cancellationToken);
                var tenant = await _tenants.GetAsync(tenantId, cancellationToken);
                await _parts.Signals.LoginsRotatedAsync(tenantId, tenant?.Version ?? 0, cancellationToken);
                _logger.LogInformation("Function app logins of tenant {TenantId} rotated by {Actor} (redis user {RedisUser})",
                    tenantId, actor, logins.RedisUser);
            }
            finally
            {
                await UnlockAsync(tenantId);
            }
        }

        /// <summary>The issued logins, or null when they were never issued (or a password is missing from the store).</summary>
        private async Task<TenantLogins?> ReadAsync(string tenantId, CancellationToken cancellationToken)
        {
            var tenant = await _tenants.GetAsync(tenantId, cancellationToken);
            if (tenant?.LoginsIssuedAt is null || string.IsNullOrEmpty(tenant.RedisUser)) return null;

            var redisPassword = await _parts.Secrets.GetAsync(tenantId, TenantLoginSecretNames.RedisLogin, cancellationToken);
            if (string.IsNullOrEmpty(redisPassword)) return null;

            string? mongoPassword = null;
            if (!string.IsNullOrEmpty(tenant.MongoUser))
            {
                mongoPassword = await _parts.Secrets.GetAsync(tenantId, TenantLoginSecretNames.MongoLogin, cancellationToken);
                if (string.IsNullOrEmpty(mongoPassword)) return null;
            }

            return new TenantLogins(tenant.RedisUser, redisPassword, tenant.MongoUser, mongoPassword, tenant.MongoDatabase);
        }

        /// <summary>New passwords: stored first, then applied, then recorded. A failure leaves the record unchanged, so the next call issues again.</summary>
        private async Task<TenantLogins> IssueAsync(string tenantId, CancellationToken cancellationToken)
        {
            var redisUser = RedisUserOf(tenantId);
            var redisPassword = NewPassword();
            await _parts.Secrets.SetAsync(tenantId, TenantLoginSecretNames.RedisLogin, redisPassword, cancellationToken);
            await _parts.Redis.ApplyAsync(tenantId, redisUser, redisPassword, cancellationToken);

            string? mongoUser = null, mongoPassword = null, mongoDatabase = null;
            if (_parts.Mongo.IsConfigured)
            {
                mongoUser = MongoUserOf(tenantId);
                mongoPassword = NewPassword();
                mongoDatabase = _parts.Mongo.DatabaseOf(tenantId);
                await _parts.Secrets.SetAsync(tenantId, TenantLoginSecretNames.MongoLogin, mongoPassword, cancellationToken);
                await _parts.Mongo.ApplyAsync(tenantId, mongoUser, mongoPassword, cancellationToken);
            }

            await _parts.Bus.ApplyAsync(tenantId, cancellationToken);
            await _tenants.SetLoginsAsync(tenantId, redisUser, mongoUser, mongoDatabase, cancellationToken);
            return new TenantLogins(redisUser, redisPassword, mongoUser, mongoPassword, mongoDatabase);
        }

        private static string NewPassword() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

        private static string LockKey(string tenantId) => $"fnos:app:login-lock:{tenantId}";

        private Task<bool> TryLockAsync(string tenantId)
            => _cache.CacheDatabase().StringSetAsync(LockKey(tenantId), "1", LockLife, When.NotExists);

        private Task UnlockAsync(string tenantId) => _cache.CacheDatabase().KeyDeleteAsync(LockKey(tenantId));
    }
}
