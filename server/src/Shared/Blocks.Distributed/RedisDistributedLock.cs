using System.Diagnostics;
using System.Globalization;
using Blocks.Genesis;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Blocks.Distributed;

/// <summary>
/// <see cref="IDistributedLock"/> on Redis <c>SET key owner NX PX ttl</c> (StackExchange.Redis
/// <c>LockTakeAsync</c>), extended with a script (<c>PEXPIRE</c> if the value is still the owner) and released with
/// <c>LockReleaseAsync</c>; both check the owner, so a holder whose lock expired and was taken by someone else can
/// neither extend nor release it.
/// <para>
/// Extend is one script round trip rather than <c>LockExtendAsync</c>: that is a WATCH/GET then MULTI/EXEC
/// transaction, and on a CPU-starved host it now and then took 0.65-1 s to answer while a script call stayed under
/// 0.14 s; that was long enough to make a leader lease give up its term.
/// </para>
/// <para>
/// Owner = <c>{machine}:{process id}:{guid}</c>, unique per acquisition. The key is
/// <c>{KeyPrefix}lock:{key}</c>.
/// </para>
/// <para>
/// Validity is tracked locally from the moment each request is sent: a handle is held until
/// <c>sent + ttl</c>, so a slow answer never makes the handle think it holds the lock longer than Redis does.
/// A request that gets no answer before the lock would expire is treated as failed.
/// </para>
/// </summary>
public sealed partial class RedisDistributedLock : IDistributedLock
{
    private readonly ICacheClient _cache;
    private readonly DistributedOptions _options;
    private readonly ILogger<RedisDistributedLock> _logger;

    public RedisDistributedLock(ICacheClient cache, IOptions<DistributedOptions> options, ILogger<RedisDistributedLock> logger)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        _cache = cache;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<ILockHandle?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
        ct.ThrowIfCancellationRequested();

        var redisKey = new RedisKey(_options.LockKey(key));
        var owner = new RedisValue(OwnerId.New());
        IDatabase db;
        var sent = Stopwatch.GetTimestamp();
        bool taken;
        try
        {
            db = _cache.CacheDatabase();
            sent = Stopwatch.GetTimestamp();
            var database = db;
            taken = await RedisCall.BoundedAsync(() => database.LockTakeAsync(redisKey, owner, ttl), ttl, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ct.IsCancellationRequested || RedisFailure.Is(ex))
        {
            ReleaseInBackground(redisKey, owner);
            ct.ThrowIfCancellationRequested();

            // Redis down, slow or misconfigured: report "not acquired"; the caller retries later.
            LogAcquireFailed(_logger, ex, key);
            return null;
        }

        if (!taken)
        {
            return null;
        }

        var handle = new RedisLockHandle(db, redisKey, owner, sent + Ticks(ttl), _logger);
        if (!handle.IsHeld)
        {
            // The answer came too late: the lock may already have expired.
            await handle.DisposeAsync().ConfigureAwait(false);
            return null;
        }

        return handle;
    }

    /// <summary>A take that timed out on our side may still land in Redis later; queue a release behind it
    /// (owner-checked, so it never removes someone else's lock).</summary>
    private void ReleaseInBackground(RedisKey key, RedisValue owner) =>
        RedisCall.InBackground(async () =>
        {
            try
            {
                await _cache.CacheDatabase().LockReleaseAsync(key, owner).ConfigureAwait(false);
            }
            catch (Exception ex) when (RedisFailure.Is(ex))
            {
                LogReleaseFailed(_logger, ex, key.ToString());
            }
        });

    internal static long Ticks(TimeSpan span) => (long)(span.TotalSeconds * Stopwatch.Frequency);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not take Redis lock {Key}; treating it as not acquired")]
    private static partial void LogAcquireFailed(ILogger logger, Exception exception, string key);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not release Redis lock {Key}; it expires on its own")]
    internal static partial void LogReleaseFailed(ILogger logger, Exception exception, string key);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not extend Redis lock {Key}; the lock is lost")]
    internal static partial void LogExtendFailed(ILogger logger, Exception? exception, string key);

    /// <param name="clock">Stopwatch timestamps; replaceable in tests.</param>
    internal sealed class RedisLockHandle(
        IDatabase db, RedisKey key, RedisValue owner, long validUntil, ILogger logger, Func<long>? clock = null)
        : ILockHandle, ILockValidity
    {
        private const int _held = 0;
        private const int _lost = 1;
        private const int _disposedState = 2;

        /// <summary>Owner-checked extend in one round trip: 1 when extended, 0 when the key is gone or not ours.</summary>
        private const string _extendScript = """
            if redis.call('GET', KEYS[1]) == ARGV[1] then
              return redis.call('PEXPIRE', KEYS[1], ARGV[2])
            end
            return 0
            """;
        private static readonly TimeSpan _releaseWait = TimeSpan.FromSeconds(2);

        private readonly Func<long> _clock = clock ?? Stopwatch.GetTimestamp;
        private long _validUntil = validUntil;
        private int _state = _held;

        public bool IsHeld => Volatile.Read(ref _state) == _held && _clock() < Interlocked.Read(ref _validUntil);

        public TimeSpan RemainingValidity
        {
            get
            {
                var remaining = Stopwatch.GetElapsedTime(_clock(), Interlocked.Read(ref _validUntil));
                return Volatile.Read(ref _state) == _held && remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
            }
        }

        public async Task<bool> ExtendAsync(TimeSpan ttl)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
            // One clock read for both "still held?" and "how long is left?": with two reads a pause between them
            // could make the remaining time negative.
            var sent = _clock();
            var remaining = Stopwatch.GetElapsedTime(sent, Interlocked.Read(ref _validUntil));
            if (Volatile.Read(ref _state) != _held || remaining <= TimeSpan.Zero)
            {
                MarkLost();
                return false;
            }

            bool extended;
            try
            {
                // No answer before the current ttl runs out means the lock may be gone: treat as lost.
                var ttlMs = (long)ttl.TotalMilliseconds;
                var result = await RedisCall.BoundedAsync(
                        () => db.ScriptEvaluateAsync(_extendScript, [key], [owner, ttlMs]), remaining)
                    .ConfigureAwait(false);
                extended = (long)result == 1;
            }
            catch (Exception ex) when (RedisFailure.Is(ex))
            {
                LogExtendFailed(logger, ex, key.ToString());
                MarkLost();
                return false;
            }

            if (!extended)
            {
                LogExtendFailed(logger, null, key.ToString());
                MarkLost();
                return false;
            }

            Interlocked.Exchange(ref _validUntil, sent + Ticks(ttl));
            return IsHeld;
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _state, _disposedState) == _disposedState)
            {
                return;
            }

            try
            {
                // Owner-checked delete; bounded so a dead Redis cannot hang the caller (the key expires anyway).
                await RedisCall.BoundedAsync(() => db.LockReleaseAsync(key, owner), _releaseWait).ConfigureAwait(false);
            }
            catch (Exception ex) when (RedisFailure.Is(ex))
            {
                LogReleaseFailed(logger, ex, key.ToString());
            }
        }

        private void MarkLost() => Interlocked.CompareExchange(ref _state, _lost, _held);
    }
}

/// <summary>Owner / holder ids: <c>{machine}:{process id}:{guid}</c>.</summary>
internal static class OwnerId
{
    private static readonly string _process =
        Environment.MachineName + ":" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + ":";

    public static string New() => _process + Guid.NewGuid().ToString("N");
}
