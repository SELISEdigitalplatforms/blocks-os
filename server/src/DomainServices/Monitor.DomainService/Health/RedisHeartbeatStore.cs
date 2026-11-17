using System.Globalization;
using Blocks.Genesis;
using StackExchange.Redis;

namespace Monitor.DomainService.Health
{
    /// <summary>
    /// Heartbeats in Redis, reached only through Genesis <c>ICacheClient.CacheDatabase()</c> (this assembly ships inside
    /// SeliseBlocks.Driver.OS and must not depend on Blocks.Distributed). Key: <c>monitor:heartbeat:{itemId}</c>, value:
    /// Unix milliseconds of the newest ping.
    /// </summary>
    public sealed class RedisHeartbeatStore : IHeartbeatStore
    {
        public const string KeyPrefix = "monitor:heartbeat:";

        /// <summary>A monitor not pinged for this long has been dead far longer than any interval allows.</summary>
        private static readonly TimeSpan Retention = TimeSpan.FromDays(30);

        private readonly ICacheClient _cache;

        public RedisHeartbeatStore(ICacheClient cache) => _cache = cache;

        public async Task RecordPingAsync(string itemId, DateTimeOffset at)
        {
            var db = _cache.CacheDatabase();
            var key = KeyPrefix + itemId;
            var millis = at.ToUnixTimeMilliseconds();

            // Keep the newest value when pings from two replicas race.
            var current = await db.StringGetAsync(key);
            if (current.HasValue && long.TryParse((string?)current, NumberStyles.Integer, CultureInfo.InvariantCulture, out var existing) && existing >= millis)
            {
                await db.KeyExpireAsync(key, Retention);
                return;
            }

            await db.StringSetAsync(key, millis.ToString(CultureInfo.InvariantCulture), Retention);
        }

        public async Task<DateTimeOffset?> GetLastPingAsync(string itemId)
        {
            var value = await _cache.CacheDatabase().StringGetAsync(KeyPrefix + itemId);
            if (!value.HasValue || !long.TryParse((string?)value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var millis))
                return null;

            return DateTimeOffset.FromUnixTimeMilliseconds(millis);
        }
    }
}
