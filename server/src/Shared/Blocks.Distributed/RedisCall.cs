namespace Blocks.Distributed;

/// <summary>
/// Runs a Redis call with a hard time bound.
/// <para>
/// StackExchange.Redis does not always return its Task at once: while earlier commands are stuck (Redis paused or
/// unreachable), some async calls (for example the transaction behind <c>LockReleaseAsync</c>) and every sync call,
/// even fire-and-forget, block the calling thread for up to the sync timeout (5 s by default). A
/// <c>WaitAsync</c> on the returned Task cannot bound that, so the call itself is started on the thread pool.
/// </para>
/// </summary>
internal static class RedisCall
{
    /// <summary>Starts <paramref name="call"/> on the thread pool and waits at most <paramref name="timeout"/>
    /// (throws <see cref="TimeoutException"/>) or until <paramref name="ct"/> is cancelled.</summary>
    public static Task<T> BoundedAsync<T>(Func<Task<T>> call, TimeSpan timeout, CancellationToken ct = default)
    {
        var task = Task.Run(call, CancellationToken.None);
        Observe(task);
        return task.WaitAsync(timeout, ct);
    }

    /// <summary>Starts <paramref name="call"/> on the thread pool without waiting for it.</summary>
    public static void InBackground(Func<Task> call) => Observe(Task.Run(call, CancellationToken.None));

    /// <summary>A call we stopped waiting for may still fail later; mark its exception observed.</summary>
    private static void Observe(Task task) =>
        task.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
}
