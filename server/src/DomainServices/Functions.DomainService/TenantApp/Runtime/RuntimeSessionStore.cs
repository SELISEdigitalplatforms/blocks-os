using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Blocks.Genesis;
using Microsoft.Extensions.Options;

namespace Functions.DomainService.TenantApp.Runtime
{
    /// <summary>A pod's runtime session: which tenant a session token belongs to.</summary>
    public sealed record RuntimeSession(string Token, string TenantId, DateTimeOffset ExpiresAt);

    /// <summary>Short-lived opaque session tokens (only their SHA-256 is stored, in the OS Redis, outside every tenant prefix).</summary>
    public interface IRuntimeSessionStore
    {
        Task<RuntimeSession> IssueAsync(string tenantId, CancellationToken cancellationToken = default);

        /// <summary>The tenant of a valid token, or null.</summary>
        Task<string?> ResolveAsync(string token, CancellationToken cancellationToken = default);
    }

    /// <summary>A fixed one-minute window counter per key (per OS instance).</summary>
    public interface IRuntimeRateLimiter
    {
        bool TryAcquire(string key, int perMinute);
    }

    /// <inheritdoc cref="IRuntimeSessionStore"/>
    public sealed class RuntimeSessionStore : IRuntimeSessionStore
    {
        private readonly ICacheClient _cache;
        private readonly FunctionAppOptions.RuntimeOptions _options;
        private readonly TimeProvider _clock;

        public RuntimeSessionStore(ICacheClient cache, IOptions<FunctionAppOptions> options, TimeProvider? clock = null)
        {
            _cache = cache;
            _options = options.Value.Runtime;
            _clock = clock ?? TimeProvider.System;
        }

        public async Task<RuntimeSession> IssueAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            var token = "fns_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            var life = TimeSpan.FromMinutes(Math.Clamp(_options.SessionMinutes, 1, 60));
            await _cache.CacheDatabase().StringSetAsync(Key(token), tenantId, life);
            return new RuntimeSession(token, tenantId, _clock.GetUtcNow() + life);
        }

        public async Task<string?> ResolveAsync(string token, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(token) || token.Length > 200 || !token.StartsWith("fns_", StringComparison.Ordinal)) return null;
            var value = await _cache.CacheDatabase().StringGetAsync(Key(token));
            return value.HasValue ? value.ToString() : null;
        }

        private static string Key(string token)
            => "fnos:app:session:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
    }

    /// <inheritdoc cref="IRuntimeRateLimiter"/>
    public sealed class RuntimeRateLimiter : IRuntimeRateLimiter
    {
        private const int MaxKeys = 50_000;
        private readonly ConcurrentDictionary<string, (long Window, int Count)> _counters = new(StringComparer.Ordinal);
        private readonly TimeProvider _clock;

        public RuntimeRateLimiter(TimeProvider? clock = null)
        {
            _clock = clock ?? TimeProvider.System;
        }

        public bool TryAcquire(string key, int perMinute)
        {
            var window = _clock.GetUtcNow().ToUnixTimeSeconds() / 60;
            if (_counters.Count > MaxKeys) _counters.Clear();
            var next = _counters.AddOrUpdate(key, _ => (window, 1), (_, current) => current.Window == window ? (window, current.Count + 1) : (window, 1));
            return next.Count <= Math.Max(1, perMinute);
        }
    }
}
