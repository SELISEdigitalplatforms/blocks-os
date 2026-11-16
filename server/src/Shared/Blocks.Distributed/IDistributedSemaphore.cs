namespace Blocks.Distributed;

/// <summary>
/// A counting semaphore shared by every replica of every host (for example a cap on concurrent calls to a paid API).
/// </summary>
public interface IDistributedSemaphore
{
    /// <summary>
    /// Waits up to <paramref name="timeout"/> for one of <paramref name="limit"/> permits of <paramref name="name"/>.
    /// Returns the permit (dispose it to give it back) or <see langword="null"/> when none became free in time or
    /// Redis is unavailable. Throws only <see cref="OperationCanceledException"/>, when <paramref name="ct"/> is
    /// cancelled.
    /// </summary>
    Task<IAsyncDisposable?> TryEnterAsync(string name, int limit, TimeSpan timeout, CancellationToken ct);
}
