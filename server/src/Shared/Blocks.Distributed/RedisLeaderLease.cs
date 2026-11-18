using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Blocks.Distributed;

/// <summary>
/// <see cref="ILeaderLease"/> on <see cref="IDistributedLock"/> (key <c>leader:{name}</c>, ttl
/// <see cref="DistributedOptions.LeaderLeaseTtl"/>, safety margin ttl/3).
/// <list type="number">
/// <item>Not leader: try to take the lock every ttl/3. A Redis failure counts as "not taken".</item>
/// <item>Validity: the lock is valid until <c>sent + ttl</c>, where <c>sent</c> is when the take (later: the last good
/// extend) was sent; if the handle reports less time left (<see cref="ILockValidity"/>), that is used. The work's
/// token is set to cancel at <c>validity - margin</c>, re-armed after every good extend. So the work is told to stop at
/// least ttl/3 before the lock can expire in Redis, however late an answer came. A take that arrives with less than
/// the margin left does not start the work at all.</item>
/// <item>Leader: run the work with a token linked to the caller's; extend the lock to a full ttl every ttl/3, counted
/// from the last send time. An extend that fails, is refused, or gets no answer within ttl/3 cancels the work's
/// token at once. Whenever the renewal loop ends, for any reason, the token is cancelled.</item>
/// <item>After the work stops, the lock is released (owner-checked) and, unless the caller is stopping or the work
/// finished on its own, the instance goes back to step 1.</item>
/// </list>
/// The margin covers the work's own stop time only if the work honours its token promptly. A leader that dies without
/// releasing is replaced once its lock expires: at most ttl plus one retry interval (ttl/3) later.
/// </summary>
public sealed partial class RedisLeaderLease : ILeaderLease
{
    private readonly IDistributedLock _locks;
    private readonly ILogger<RedisLeaderLease> _logger;
    private readonly TimeSpan _ttl;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _margin;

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
        _margin = _ttl / 3;
    }

    public async Task RunWhileLeaderAsync(string name, Func<CancellationToken, Task> work, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(work);

        var key = "leader:" + name;
        while (!ct.IsCancellationRequested)
        {
            ILockHandle? handle;
            var sent = Stopwatch.GetTimestamp();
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
                    finished = await RunTermAsync(name, handle, sent, work, ct).ConfigureAwait(false);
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
    /// (lease lost or caller stopping) or never started. Rethrows the work's own failures.</summary>
    private async Task<bool> RunTermAsync(
        string name, ILockHandle handle, long takeSent, Func<CancellationToken, Task> work, CancellationToken ct)
    {
        var untilDeadline = UntilDeadline(ValidUntil(handle, takeSent));
        if (untilDeadline <= TimeSpan.Zero)
        {
            LogTooLittleLeft(_logger, name);
            return false;
        }

        var term = CancellationTokenSource.CreateLinkedTokenSource(ct);
        term.CancelAfter(untilDeadline);

        LogBecameLeader(_logger, name);
        var token = term.Token;
        var renewal = RenewAsync(name, handle, takeSent, term);
        Exception? workError = null;
        try
        {
            // Task.Run so a work delegate that blocks before its first await cannot hold up renewal.
            await Task.Run(() => work(token), CancellationToken.None).ConfigureAwait(false);
            return !StoppedByLease(name, token, ct);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            StoppedByLease(name, token, ct);
            return false;
        }
        catch (Exception ex)
        {
            workError = ex;
            throw;
        }
        finally
        {
            // The work has stopped: stop renewing, then the caller releases the lock.
            await term.CancelAsync().ConfigureAwait(false);
            try
            {
                await renewal.ConfigureAwait(false);
            }
            catch (Exception ex) when (workError is not null)
            {
                // Keep the work's own exception; the renewal failure is only logged.
                LogRenewalFailed(_logger, ex, name);
            }

            term.Dispose();
        }
    }

    /// <summary>True (and logged) when the term ended because the lease could not be kept, not because the caller
    /// is stopping.</summary>
    private bool StoppedByLease(string name, CancellationToken term, CancellationToken caller)
    {
        if (!term.IsCancellationRequested || caller.IsCancellationRequested)
        {
            return false;
        }

        LogLeaseLost(_logger, name);
        return true;
    }

    /// <summary>Extends every ttl/3 (counted from the last send) until the term ends, re-arming the deadline after
    /// each good extend. Whenever this loop ends, for any reason, the term is cancelled: the work never runs without
    /// renewal.</summary>
    private async Task RenewAsync(string name, ILockHandle handle, long lastSent, CancellationTokenSource term)
    {
        var token = term.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var wait = _interval - Stopwatch.GetElapsedTime(lastSent);
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, token).ConfigureAwait(false);
                }

                var sent = Stopwatch.GetTimestamp();
                bool renewed;
                try
                {
                    // ExtendAsync never throws for Redis failures; bound it to ttl/3 so a hanging Redis is noticed
                    // early. The deadline cancels the token anyway if validity minus the margin runs out first.
                    renewed = await handle.ExtendAsync(_ttl).WaitAsync(_interval, token).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    renewed = false;
                }

                if (!renewed || !ArmDeadline(term, ValidUntil(handle, sent)))
                {
                    LogRenewalRefused(_logger, name);
                    return;
                }

                lastSent = sent;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Term over (work done, caller stopping, or deadline reached).
        }
        finally
        {
            await term.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Stopwatch timestamp until which the lock is surely valid: <paramref name="sent"/> + ttl, or less if
    /// the handle says so.</summary>
    private long ValidUntil(ILockHandle handle, long sent)
    {
        var validUntil = sent + Ticks(_ttl);
        if (handle is ILockValidity validity)
        {
            var remaining = validity.RemainingValidity;
            if (remaining < _ttl)
            {
                validUntil = Math.Min(validUntil, Stopwatch.GetTimestamp() + Ticks(remaining));
            }
        }

        return validUntil;
    }

    /// <summary>Cancels <paramref name="term"/> at <paramref name="validUntil"/> minus the margin; false (and
    /// cancelled at once) when that moment has already passed.</summary>
    private bool ArmDeadline(CancellationTokenSource term, long validUntil)
    {
        var left = UntilDeadline(validUntil);
        if (left <= TimeSpan.Zero)
        {
            term.Cancel();
            return false;
        }

        term.CancelAfter(left);
        return true;
    }

    /// <summary>Time from now until <paramref name="validUntil"/> minus the margin (zero or less: already due).</summary>
    private TimeSpan UntilDeadline(long validUntil) =>
        Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), validUntil) - _margin;

    private static long Ticks(TimeSpan span) => (long)(span.TotalSeconds * Stopwatch.Frequency);

    [LoggerMessage(Level = LogLevel.Information, Message = "Became leader for {Name}")]
    private static partial void LogBecameLeader(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Took the leader lease for {Name} too late to use it; retrying")]
    private static partial void LogTooLittleLeft(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not renew the leader lease for {Name} in time")]
    private static partial void LogRenewalRefused(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Lost the leader lease for {Name}; work cancelled, waiting to take it again")]
    private static partial void LogLeaseLost(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Error, Message = "Leader lease renewal for {Name} failed while the work failed")]
    private static partial void LogRenewalFailed(ILogger logger, Exception exception, string name);
}
