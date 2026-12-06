using System.Globalization;
using System.Text.Json;
using Blocks.Genesis;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Tenants;
using StackExchange.Redis;

namespace Functions.DomainService.TenantApp.Runtime
{
    /// <summary>
    /// Writes a tenant's snapshot to the Blocks Redis (<c>fnsys:snapshot:{tenantId}</c>) for the blocks-functions service
    /// door, which starts pods from it without calling OS. Never written to the tenant Redis: tenant pods cannot reach
    /// <c>fnsys:*</c>.
    /// </summary>
    public interface ITenantSnapshotPublisher
    {
        /// <summary>
        /// Composes the snapshot and stores it only when its <c>tenant.version</c> is higher than the stored one (one
        /// script, so two writers never put an older one over a newer one). False when nothing was written: no function app
        /// record, or the stored snapshot is as new. Throws when Redis or the project settings cannot be read.
        /// </summary>
        Task<bool> PublishAsync(string tenantId, CancellationToken cancellationToken = default);

        /// <summary>Stores a composed snapshot with the same version rule as <see cref="PublishAsync"/>. True when it was written.</summary>
        Task<bool> WriteAsync(TenantSnapshot snapshot, CancellationToken cancellationToken = default);

        /// <summary>The stored snapshot; null when there is none or it cannot be read.</summary>
        Task<TenantSnapshot?> ReadAsync(string tenantId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="ITenantSnapshotPublisher"/>
    public sealed class TenantSnapshotPublisher(IFunctionAppTenantRepository tenants, IBootstrapComposer composer, ICacheClient cache) : ITenantSnapshotPublisher
    {
        // KEYS: snapshot. ARGV: snapshot json, its version. A missing or unreadable stored snapshot counts as older.
        internal const string WriteIfNewerScript = """
            local stored = redis.call('GET', KEYS[1])
            if stored then
              local ok, doc = pcall(cjson.decode, stored)
              if ok and type(doc) == 'table' and type(doc['tenant']) == 'table' and type(doc['tenant']['version']) == 'number'
                  and doc['tenant']['version'] >= tonumber(ARGV[2]) then
                return 0
              end
            end
            redis.call('SET', KEYS[1], ARGV[1])
            return 1
            """;

        public static string Key(string tenantId) => $"fnsys:snapshot:{tenantId}";

        public async Task<bool> PublishAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            var tenant = await tenants.GetAsync(tenantId, cancellationToken);
            if (tenant is null) return false;

            return await WriteAsync(await composer.ComposeSnapshotAsync(tenant, cancellationToken), cancellationToken);
        }

        public async Task<bool> WriteAsync(TenantSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            var written = await cache.CacheDatabase().ScriptEvaluateAsync(
                WriteIfNewerScript, [Key(snapshot.Tenant.TenantId)],
                [JsonSerializer.Serialize(snapshot), snapshot.Tenant.Version.ToString(CultureInfo.InvariantCulture)]);
            return (int)written == 1;
        }

        public async Task<TenantSnapshot?> ReadAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            var stored = await cache.CacheDatabase().StringGetAsync(Key(tenantId));
            if (stored.IsNullOrEmpty) return null;
            try
            {
                return JsonSerializer.Deserialize<TenantSnapshot>((string)stored);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
