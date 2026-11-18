using System.Diagnostics;
using System.Security.Cryptography;
using Blocks.Genesis;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Blocks.Distributed;

/// <summary>
/// <see cref="IDistributedSemaphore"/> on a Redis sorted set <c>{KeyPrefix}semaphore:{name}</c>.
/// <list type="bullet">
/// <item>Member = holder id (<c>{machine}:{process id}:{guid}</c>, one per permit); score = the permit's expiry in
/// Redis server time (ms), so client clock skew does not matter.</item>
/// <item>Enter (one Lua script, atomic): drop members whose expiry has passed, count the rest, and if fewer than
/// <c>limit</c> add this holder with expiry now + <see cref="DistributedOptions.SemaphorePermitTtl"/>. The key's own
/// expiry is raised to at least that ttl, so an idle key disappears.</item>
/// <item>While held, the permit is renewed every ttl/3, counted from when the last good renewal (or the enter) was
/// sent (script: only if still present and not expired). A renewal that fails or gets no answer within ttl/3 is
/// retried after ttl/12, not a whole ttl/3 later, so one slow answer does not use up the rest of the permit's life.
/// Release is <c>ZREM</c>.</item>
/// <item>Crash safety: a holder that dies stops renewing, its entry expires within one ttl and the next enter drops it.
/// A permit that is never disposed in a live process is renewed for as long as the process lives: always use
/// <c>await using</c>.</item>
/// <item>Waiting: retry every 50-150 ms (random) until the timeout. Waiters are not queued, so there is no strict
/// FIFO; the random spacing keeps it fair enough for a throttle.</item>
/// <item>A renewal that fails (Redis down) is logged and retried; if the entry expires meanwhile, another holder may
/// briefly get in, so the limit can be exceeded during a Redis outage longer than a ttl, or while the holder's process
/// is frozen (CPU starved, paused) for more than two thirds of a ttl. The holder is not told: this is a throttle, not
/// mutual exclusion; use <see cref="ILeaderLease"/> or <see cref="IDistributedLock"/> for that. Enter itself never
/// over-admits: when Redis is unavailable it returns null.</item>
/// </list>
/// </summary>
public sealed partial class RedisDistributedSemaphore : IDistributedSemaphore
{
    private const string _enterScript = """
        local t = redis.call('TIME')
        local now = tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
        local ttl = tonumber(ARGV[3])
        redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', now)
        if redis.call('ZCARD', KEYS[1]) >= tonumber(ARGV[2]) then
          return 0
        end
        redis.call('ZADD', KEYS[1], now + ttl, ARGV[1])
        if redis.call('PTTL', KEYS[1]) < ttl then
          redis.call('PEXPIRE', KEYS[1], ttl)
        end
        return 1
        """;

    private const string _renewScript = """
        local t = redis.call('TIME')
        local now = tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
        local ttl = tonumber(ARGV[2])
        local expiry = redis.call('ZSCORE', KEYS[1], ARGV[1])
        if not expiry or tonumber(expiry) <= now then
          redis.call('ZREM', KEYS[1], ARGV[1])
          return 0
        end
        redis.call('ZADD', KEYS[1], 'XX', now + ttl, ARGV[1])
        if redis.call('PTTL', KEYS[1]) < ttl then
          redis.call('PEXPIRE', KEYS[1], ttl)
        end
        return 1
        """;

    private static readonly TimeSpan _minAttemptWait = TimeSpan.FromMilliseconds(500);

    private readonly ICacheClient _cache;
    private readonly DistributedOptions _options;
    private readonly ILogger<RedisDistributedSemaphore> _logger;
    private readonly TimeSpan _permitTtl;

    public RedisDistributedSemaphore(ICacheClient cache, IOptions<DistributedOptions> options, ILogger<RedisDistributedSemaphore> logger)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        _cache = cache;
        _options = options.Value;
        _logger = logger;
        _permitTtl = _options.SemaphorePermitTtl;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_permitTtl, TimeSpan.Zero, nameof(DistributedOptions.SemaphorePermitTtl));
    }

    public async Task<IAsyncDisposable?> TryEnterAsync(string name, int limit, TimeSpan timeout, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);
        ct.ThrowIfCancellationRequested();

        var key = new RedisKey(_options.SemaphoreKey(name));
        var holder = new RedisValue(OwnerId.New());
        var ttlMs = (long)_permitTtl.TotalMilliseconds;
        var started = Stopwatch.GetTimestamp();

        while (true)
        {
            var left = timeout - Stopwatch.GetElapsedTime(started);
            var attemptWait = left > _minAttemptWait ? left : _minAttemptWait;
            if (attemptWait > _permitTtl)
            {
                attemptWait = _permitTtl;
            }

            IDatabase db;
            bool entered;
            var sent = Stopwatch.GetTimestamp();
            try
            {
                db = _cache.CacheDatabase();
                sent = Stopwatch.GetTimestamp();
                var database = db;
                var result = await RedisCall.BoundedAsync(
                    () => database.ScriptEvaluateAsync(_enterScript, [key], [holder, limit, ttlMs]), attemptWait, ct)
                    .ConfigureAwait(false);
                entered = (long)result == 1;
            }
            catch (Exception ex) when (ct.IsCancellationRequested || RedisFailure.Is(ex))
            {
                ReleaseInBackground(key, holder);
                ct.ThrowIfCancellationRequested();
                LogEnterFailed(_logger, ex, name);
                return null;
            }

            if (entered)
            {
                return new Permit(db, key, holder, ttlMs, _permitTtl / 3, sent, _logger, name);
            }

            left = timeout - Stopwatch.GetElapsedTime(started);
            if (left <= TimeSpan.Zero)
            {
                return null;
            }

            var pause = TimeSpan.FromMilliseconds(RandomNumberGenerator.GetInt32(50, 150));
            await Task.Delay(pause < left ? pause : left, ct).ConfigureAwait(false);
        }
    }

    /// <summary>An enter that timed out on our side may still land later; queue a removal behind it.</summary>
    private void ReleaseInBackground(RedisKey key, RedisValue holder) =>
        RedisCall.InBackground(async () =>
        {
            try
            {
                await _cache.CacheDatabase().SortedSetRemoveAsync(key, holder).ConfigureAwait(false);
            }
            catch (Exception ex) when (RedisFailure.Is(ex))
            {
                LogReleaseFailed(_logger, ex, key.ToString());
            }
        });

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not enter Redis semaphore {Name}; treating it as full")]
    private static partial void LogEnterFailed(ILogger logger, Exception exception, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not renew a permit of Redis semaphore {Name}; retrying")]
    private static partial void LogRenewFailed(ILogger logger, Exception exception, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A permit of Redis semaphore {Name} expired while held")]
    private static partial void LogPermitExpired(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not release permit {Key}; it expires on its own")]
    private static partial void LogReleaseFailed(ILogger logger, Exception exception, string key);

    private sealed class Permit : IAsyncDisposable
    {
        private readonly IDatabase _db;
        private readonly RedisKey _key;
        private readonly RedisValue _holder;
        private readonly long _ttlMs;
        private readonly TimeSpan _interval;
        private readonly TimeSpan _retryPause;
        private readonly long _enterSent;
        private readonly ILogger _logger;
        private readonly string _name;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _renewal;
        private int _disposed;

        public Permit(
            IDatabase db, RedisKey key, RedisValue holder, long ttlMs, TimeSpan interval, long enterSent, ILogger logger,
            string name)
        {
            _db = db;
            _key = key;
            _holder = holder;
            _ttlMs = ttlMs;
            _interval = interval;
            _retryPause = interval / 4;
            _enterSent = enterSent;
            _logger = logger;
            _name = name;
            _renewal = Task.Run(RenewAsync);
        }

        private async Task RenewAsync()
        {
            var lastSent = _enterSent;
            var retry = false;
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    // Due ttl/3 after the last good send, so neither a slow answer nor a late wake-up pushes the
                    // schedule back; after a failure, retry soon.
                    var wait = retry ? _retryPause : _interval - Stopwatch.GetElapsedTime(lastSent);
                    if (wait > TimeSpan.Zero)
                    {
                        await Task.Delay(wait, _stop.Token).ConfigureAwait(false);
                    }

                    retry = true;
                    var sent = Stopwatch.GetTimestamp();
                    var result = await RedisCall.BoundedAsync(
                        () => _db.ScriptEvaluateAsync(_renewScript, [_key], [_holder, _ttlMs]), _interval, _stop.Token)
                        .ConfigureAwait(false);
                    if ((long)result == 0)
                    {
                        // Our entry is gone; another holder may have taken the slot. Nothing to renew.
                        LogPermitExpired(_logger, _name);
                        return;
                    }

                    lastSent = sent;
                    retry = false;
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return; // the connection is gone for good
                }
                catch (Exception ex) when (RedisFailure.Is(ex))
                {
                    LogRenewFailed(_logger, ex, _name);
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }

            await _stop.CancelAsync().ConfigureAwait(false);
            await _renewal.ConfigureAwait(false);
            _stop.Dispose();
            try
            {
                await RedisCall.BoundedAsync(() => _db.SortedSetRemoveAsync(_key, _holder), TimeSpan.FromSeconds(2))
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (RedisFailure.Is(ex))
            {
                LogReleaseFailed(_logger, ex, _key.ToString());
            }
        }
    }
}
