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

        /// <summary>
        /// Newest wins, in one Redis step: set the value only if there is none or it is older; refresh the retention
        /// either way. A read-then-write would let an older ping from another replica overwrite a newer one.
        /// </summary>
        private const string SetIfNewerScript = @"
local current = tonumber(redis.call('GET', KEYS[1]))
local candidate = tonumber(ARGV[1])
if (not current) or current < candidate then
  redis.call('SET', KEYS[1], ARGV[1], 'EX', ARGV[2])
  return 1
end
redis.call('EXPIRE', KEYS[1], ARGV[2])
return 0";

        public async Task RecordPingAsync(string itemId, DateTimeOffset at)
        {
            var millis = at.ToUnixTimeMilliseconds();
            await _cache.CacheDatabase().ScriptEvaluateAsync(
                SetIfNewerScript,
                [new RedisKey(KeyPrefix + itemId)],
                [millis.ToString(CultureInfo.InvariantCulture), ((long)Retention.TotalSeconds).ToString(CultureInfo.InvariantCulture)]);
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
