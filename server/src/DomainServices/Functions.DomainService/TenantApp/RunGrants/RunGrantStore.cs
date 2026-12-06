using Blocks.Genesis;
using StackExchange.Redis;

namespace Functions.DomainService.TenantApp.RunGrants
{
    /// <summary>
    /// What a new run grant records (the Genesis grant id is a bearer credential: never logged or returned).
    /// <paramref name="FirstAttempt"/>: the first attempt it serves. 2 for an HTTP run (attempt 1 runs with the caller's
    /// own token); 1 for an Action run (it has no caller token, so every attempt gets one from the grant).
    /// </summary>
    public sealed record RunGrantRecord(string TenantId, string RunId, string FunctionId, string UserId, string GrantId, int MaxAttempts, DateTimeOffset ExpiresAt, int FirstAttempt = 2);

    /// <summary>The limits a hold is checked against.</summary>
    public sealed record RunGrantCaps(int MaxPerTenant, int MaxPerUser);

    /// <summary>Why a hold was or was not stored.</summary>
    public enum RunGrantHoldOutcome
    {
        Held = 0,
        AlreadyHeld = 1,
        TenantFull = 2,
        UserFull = 3,
    }

    /// <summary>Why an attempt did or did not get the grant id.</summary>
    public enum RunGrantTakeOutcome
    {
        Taken = 0,
        NotFound = 1,
        AttemptUsed = 2,
        OverMaxAttempts = 3,
    }

    /// <summary>The grant id handed to one attempt, or why there is none.</summary>
    public sealed record RunGrantTake(RunGrantTakeOutcome Outcome, string? GrantId);

    /// <summary>
    /// The run grants of each project, keyed by tenant + run id. Every check and change is one Redis script, so two
    /// replicas or two retries never both win. Data access only; the rules are in <see cref="RunGrantService"/>.
    /// </summary>
    public interface IRunGrantStore
    {
        Task<RunGrantHoldOutcome> HoldAsync(RunGrantRecord record, RunGrantCaps caps, DateTimeOffset now);

        /// <summary>Marks <paramref name="attempt"/> as served and returns the grant id, once per attempt, in rising order only.</summary>
        Task<RunGrantTake> TakeAttemptAsync(string tenantId, string runId, string functionId, int attempt, DateTimeOffset now);

        /// <summary>Removes the run's grant of that function; returns its Genesis grant id, or null when there was none.</summary>
        Task<string?> ReleaseAsync(string tenantId, string runId, string functionId);
    }

    /// <inheritdoc cref="IRunGrantStore"/>
    /// <remarks>
    /// Keys share the <c>{tenantId}</c> hash tag (one cluster slot per project): the run's hash
    /// (<c>g</c> grant id, <c>f</c> function, <c>u</c> user, <c>m</c> max attempts, <c>a</c> last attempt served,
    /// <c>x</c> end in ms), the project index and the user index (sorted sets scored by the end).
    /// </remarks>
    public sealed class RedisRunGrantStore(ICacheClient cache) : IRunGrantStore
    {
        private const string FieldUser = "u";

        // KEYS: run, project index, user index. ARGV: grant, function, user, max attempts, end ms, now ms, max per
        // project, max per user, life ms, run id, last attempt already served (first attempt it serves - 1).
        private const string HoldScript = """
            redis.call('ZREMRANGEBYSCORE', KEYS[2], '-inf', ARGV[6])
            redis.call('ZREMRANGEBYSCORE', KEYS[3], '-inf', ARGV[6])
            if redis.call('EXISTS', KEYS[1]) == 1 then return 1 end
            if redis.call('ZCARD', KEYS[2]) >= tonumber(ARGV[7]) then return 2 end
            if redis.call('ZCARD', KEYS[3]) >= tonumber(ARGV[8]) then return 3 end
            redis.call('HSET', KEYS[1], 'g', ARGV[1], 'f', ARGV[2], 'u', ARGV[3], 'm', ARGV[4], 'a', ARGV[11], 'x', ARGV[5])
            redis.call('PEXPIRE', KEYS[1], ARGV[9])
            redis.call('ZADD', KEYS[2], ARGV[5], ARGV[10])
            redis.call('PEXPIRE', KEYS[2], ARGV[9])
            redis.call('ZADD', KEYS[3], ARGV[5], ARGV[10])
            redis.call('PEXPIRE', KEYS[3], ARGV[9])
            return 0
            """;

        // KEYS: run. ARGV: function, attempt, now ms. A wrong function reads as "not found": it reveals nothing.
        private const string TakeScript = """
            local v = redis.call('HMGET', KEYS[1], 'g', 'f', 'm', 'a', 'x')
            if not v[1] or v[2] ~= ARGV[1] or tonumber(v[5]) <= tonumber(ARGV[3]) then return {1} end
            local attempt = tonumber(ARGV[2])
            if attempt > tonumber(v[3]) then return {3} end
            if attempt <= tonumber(v[4]) then return {2} end
            redis.call('HSET', KEYS[1], 'a', ARGV[2])
            return {0, v[1]}
            """;

        // KEYS: run, project index, user index. ARGV: run id, function. Another function's run is left alone.
        private const string ReleaseScript = """
            local v = redis.call('HMGET', KEYS[1], 'g', 'f')
            local g = v[1]
            if g and v[2] ~= ARGV[2] then return false end
            redis.call('DEL', KEYS[1])
            redis.call('ZREM', KEYS[2], ARGV[1])
            redis.call('ZREM', KEYS[3], ARGV[1])
            if g then return g end
            return false
            """;

        public static string RunKey(string tenantId, string runId) => $"fn:rungrant:{{{tenantId}}}:run:{runId}";

        public static string TenantIndexKey(string tenantId) => $"fn:rungrant:{{{tenantId}}}:all";

        public static string UserIndexKey(string tenantId, string userId) => $"fn:rungrant:{{{tenantId}}}:user:{userId}";

        public async Task<RunGrantHoldOutcome> HoldAsync(RunGrantRecord record, RunGrantCaps caps, DateTimeOffset now)
        {
            var lifeMs = Math.Max(1, (long)(record.ExpiresAt - now).TotalMilliseconds);
            var result = await cache.CacheDatabase().ScriptEvaluateAsync(
                HoldScript,
                [RunKey(record.TenantId, record.RunId), TenantIndexKey(record.TenantId), UserIndexKey(record.TenantId, record.UserId)],
                [
                    record.GrantId, record.FunctionId, record.UserId, record.MaxAttempts, record.ExpiresAt.ToUnixTimeMilliseconds(),
                    now.ToUnixTimeMilliseconds(), caps.MaxPerTenant, caps.MaxPerUser, lifeMs, record.RunId, record.FirstAttempt - 1,
                ]);
            return (RunGrantHoldOutcome)(int)result;
        }

        public async Task<RunGrantTake> TakeAttemptAsync(string tenantId, string runId, string functionId, int attempt, DateTimeOffset now)
        {
            var result = (RedisResult[])(await cache.CacheDatabase().ScriptEvaluateAsync(
                TakeScript, [RunKey(tenantId, runId)], [functionId, attempt, now.ToUnixTimeMilliseconds()]));
            var outcome = (RunGrantTakeOutcome)(int)result[0];
            return new RunGrantTake(outcome, outcome == RunGrantTakeOutcome.Taken ? (string?)result[1] : null);
        }

        public async Task<string?> ReleaseAsync(string tenantId, string runId, string functionId)
        {
            var database = cache.CacheDatabase();
            // The user index key needs the user, which only the run's hash knows; a release that races a new hold of
            // the same run id cannot happen (run ids are unique and a hold of an existing run is refused).
            var user = (string?)await database.HashGetAsync(RunKey(tenantId, runId), FieldUser);
            var result = await database.ScriptEvaluateAsync(
                ReleaseScript,
                [RunKey(tenantId, runId), TenantIndexKey(tenantId), UserIndexKey(tenantId, user ?? string.Empty)],
                [runId, functionId]);
            return result.IsNull ? null : (string?)result;
        }
    }
}
