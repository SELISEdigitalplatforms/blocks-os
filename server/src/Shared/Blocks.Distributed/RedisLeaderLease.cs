using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Blocks.Distributed;

/// <summary>
/// <see cref="ILeaderLease"/> on <see cref="IDistributedLock"/> (key <c>leader:{name}</c>, ttl
/// <see cref="DistributedOptions.LeaderLeaseTtl"/>).
/// <list type="number">
/// <item>Not leader: try to take the lock every ttl/3. A Redis failure counts as "not taken".</item>
/// <item>Leader: run the work with a token linked to the caller's; every ttl/3 extend the lock to a full ttl.</item>
/// <item>An extend that fails, is refused, or gets no answer within ttl/3 cancels the work's token at once. Since the
/// last good renewal was sent at most ttl/3 before the next one starts, the work is cancelled no later than about
/// 2/3 of a ttl after it, before the lock can expire and another instance take it.</item>
/// <item>After the work stops, the lock is released (owner-checked) and, unless the caller is stopping or the work
/// finished on its own, the instance goes back to step 1.</item>
/// </list>
/// A leader that dies without releasing is replaced once its lock expires: at most ttl plus one retry interval
/// (ttl/3) later.
/// </summary>
public sealed partial class RedisLeaderLease : ILeaderLease
{
    private readonly IDistributedLock _locks;
    private readonly ILogger<RedisLeaderLease> _logger;
    private readonly TimeSpan _ttl;
    private readonly TimeSpan _interval;

    public RedisLeaderLease(IDistributedLock locks, IOptions<DistributedOptions> options, ILogger<RedisLeaderLease> logger)
    {
        ArgumentNullException.ThrowIfNull(locks);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        _locks = locks;
        _logger = logger;
        _ttl = options.Value.LeaderLeaseTtl;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_ttl, TimeSpan.Zero, nameof(DistributedOptions.LeaderLeaseTtl));
        _interval = _ttl / 3;
    }

    public async Task RunWhileLeaderAsync(string name, Func<CancellationToken, Task> work, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(work);

        var key = "leader:" + name;
        while (!ct.IsCancellationRequested)
        {
            ILockHandle? handle;
            try
            {
                handle = await _locks.TryAcquireAsync(key, _ttl, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }

            if (handle is not null)
            {
                bool finished;
                await using (handle.ConfigureAwait(false))
                {
                    LogBecameLeader(_logger, name);
                    finished = await RunTermAsync(name, handle, work, ct).ConfigureAwait(false);
                }

                if (finished)
                {
                    return;
                }
            }

            try
            {
                await Task.Delay(_interval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One term as leader. Returns true when the work completed on its own; false when it was stopped
    /// (lease lost or caller stopping). Rethrows the work's own failures.</summary>
    private async Task<bool> RunTermAsync(string name, ILockHandle handle, Func<CancellationToken, Task> work, CancellationToken ct)
    {
        var term = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = term.Token;
        var renewal = RenewAsync(name, handle, term);
        try
        {
            // Task.Run so a work delegate that blocks before its first await cannot hold up renewal.
            await Task.Run(() => work(token), CancellationToken.None).ConfigureAwait(false);
            return !token.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            // The work has stopped: stop renewing, then the caller releases the lock.
            await term.CancelAsync().ConfigureAwait(false);
            await renewal.ConfigureAwait(false);
            term.Dispose();
        }
    }

    /// <summary>Renews every ttl/3 until the term ends. Whenever this loop ends, for any reason, the term is
    /// cancelled: the work never runs without renewal.</summary>
    private async Task RenewAsync(string name, ILockHandle handle, CancellationTokenSource term)
    {
        var token = term.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(_interval, token).ConfigureAwait(false);

                bool renewed;
                try
                {
                    // ExtendAsync never throws for Redis failures; bound it to ttl/3 so a hanging Redis is
                    // noticed well before the lock can expire.
                    renewed = await handle.ExtendAsync(_ttl).WaitAsync(_interval, token).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    renewed = false;
                }

                if (!renewed)
                {
                    LogLeaseLost(_logger, name);
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Term over.
        }
        finally
        {
            await term.CancelAsync().ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Became leader for {Name}")]
    private static partial void LogBecameLeader(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Lost the leader lease for {Name}; work cancelled, waiting to take it again")]
    private static partial void LogLeaseLost(ILogger logger, string name);
}
