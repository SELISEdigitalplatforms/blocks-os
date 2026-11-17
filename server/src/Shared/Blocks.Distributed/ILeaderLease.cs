namespace Blocks.Distributed;

/// <summary>
/// Runs work on at most one instance at a time (per <c>name</c>), across all replicas.
/// </summary>
public interface ILeaderLease
{
    /// <summary>
    /// Waits until this instance holds the lease <paramref name="name"/>, then runs <paramref name="work"/> while
    /// renewing the lease every ttl/3 (<see cref="DistributedOptions.LeaderLeaseTtl"/>). The token passed to
    /// <paramref name="work"/> is cancelled the moment a renewal fails or does not answer in time, which is before the
    /// lease can expire in Redis. After a loss the instance goes back to waiting for the lease.
    /// <para>
    /// Returns when <paramref name="ct"/> is cancelled or when <paramref name="work"/> completes on its own (the lease
    /// is released either way). An exception thrown by <paramref name="work"/> (other than cancellation after a loss)
    /// is rethrown after the lease is released. Redis failures never throw; the instance simply is not leader.
    /// </para>
    /// <para><paramref name="work"/> must honour its token: a lease is safe only if the work stops when told.</para>
    /// </summary>
    Task RunWhileLeaderAsync(string name, Func<CancellationToken, Task> work, CancellationToken ct);
}
