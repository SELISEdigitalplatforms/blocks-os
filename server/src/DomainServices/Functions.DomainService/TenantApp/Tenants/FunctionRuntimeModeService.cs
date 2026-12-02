using System.Collections.Concurrent;

namespace Functions.DomainService.TenantApp.Tenants
{
    /// <summary>
    /// Which path serves a tenant's functions: the old runner (default) or the Function App pods. A database error
    /// is thrown, never guessed: the caller retries or dead-letters instead of picking a path.
    /// </summary>
    public interface IFunctionRuntimeModeService
    {
        Task<bool> IsPodsAsync(string tenantId, CancellationToken cancellationToken = default);

        /// <summary>Forgets the cached answer of one tenant (after a switch on this instance).</summary>
        void Forget(string tenantId);
    }

    /// <inheritdoc cref="IFunctionRuntimeModeService"/>
    public sealed class FunctionRuntimeModeService : IFunctionRuntimeModeService
    {
        /// <summary>A switch reaches every OS instance within this time.</summary>
        internal static readonly TimeSpan CacheLife = TimeSpan.FromSeconds(10);

        private readonly IFunctionAppTenantRepository _tenants;
        private readonly TimeProvider _clock;
        private readonly ConcurrentDictionary<string, (bool Pods, DateTimeOffset Until)> _cache = new(StringComparer.Ordinal);

        public FunctionRuntimeModeService(IFunctionAppTenantRepository tenants, TimeProvider? clock = null)
        {
            _tenants = tenants;
            _clock = clock ?? TimeProvider.System;
        }

        public async Task<bool> IsPodsAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(tenantId)) return false;
            var now = _clock.GetUtcNow();
            if (_cache.TryGetValue(tenantId, out var hit) && hit.Until > now) return hit.Pods;

            var tenant = await _tenants.GetAsync(tenantId, cancellationToken);
            var pods = tenant?.Runtime == FunctionAppConstants.RuntimePods;
            _cache[tenantId] = (pods, now + CacheLife);
            return pods;
        }

        public void Forget(string tenantId) => _cache.TryRemove(tenantId, out _);
    }
}
