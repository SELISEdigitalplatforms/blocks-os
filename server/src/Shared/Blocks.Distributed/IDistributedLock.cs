namespace Blocks.Distributed;

/// <summary>
/// A Redis lock shared by every replica of every host.
/// <para>
/// <see cref="TryAcquireAsync"/> never throws for a Redis failure: when Redis is unavailable it returns
/// <see langword="null"/>, exactly as when another owner holds the key. Callers skip the work and retry later;
/// they never run it unlocked.
/// </para>
/// </summary>
public interface IDistributedLock
{
    /// <summary>
    /// Tries once to take <paramref name="key"/> for <paramref name="ttl"/>. Returns a handle when taken, or
    /// <see langword="null"/> when another owner holds it or Redis did not answer within <paramref name="ttl"/>.
    /// Throws only <see cref="OperationCanceledException"/>, when <paramref name="ct"/> is cancelled.
    /// </summary>
    Task<ILockHandle?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct);
}

/// <summary>A held lock. Disposing releases it (only if this owner still holds it).</summary>
public interface ILockHandle : IAsyncDisposable
{
    /// <summary>
    /// True while this owner holds the lock as far as this process can tell: not disposed, no failed
    /// <see cref="ExtendAsync"/>, and the last granted ttl (measured from when the request was sent) not yet over.
    /// Once false it stays false.
    /// </summary>
    bool IsHeld { get; }

    /// <summary>
    /// Resets the lock's expiry to <paramref name="ttl"/> from now. Returns false (and the handle is lost for good)
    /// when the lock is no longer held, Redis refused, or Redis did not answer before the current ttl ran out.
    /// Never throws for a Redis failure.
    /// </summary>
    Task<bool> ExtendAsync(TimeSpan ttl);
}

/// <summary>Implemented by handles that know how long their lock is still valid (from when the last take or extend
/// was sent). <see cref="RedisLeaderLease"/> uses it to stop work with a safety margin before the lock can expire.</summary>
internal interface ILockValidity
{
    /// <summary>Time left before the lock may expire in Redis; zero once lost or disposed.</summary>
    TimeSpan RemainingValidity { get; }
}
