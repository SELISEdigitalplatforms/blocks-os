namespace Blocks.Distributed;

/// <summary>
/// Fire-and-forget notifications between replicas (Redis pub/sub). Delivery is at most once: a subscriber that is
/// disconnected when a signal is published never sees it, so a signal only speeds things up (for example "reload
/// now"); it must never be the only way a change is picked up.
/// </summary>
public interface IClusterSignal
{
    /// <summary>Publishes <paramref name="payload"/> to every current subscriber of <paramref name="channel"/>.
    /// Throws when Redis is unavailable.</summary>
    Task PublishAsync(string channel, string payload);

    /// <summary>
    /// Calls <paramref name="handler"/> for each payload published to <paramref name="channel"/>, one at a time and
    /// in arrival order. The subscription is set up in the background and retried until it succeeds; exceptions from
    /// <paramref name="handler"/> are logged and do not end it. Dispose to unsubscribe.
    /// </summary>
    IDisposable Subscribe(string channel, Func<string, Task> handler);
}
