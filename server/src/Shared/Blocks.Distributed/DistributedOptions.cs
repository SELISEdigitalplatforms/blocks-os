namespace Blocks.Distributed;

/// <summary>Settings for <c>AddBlocksDistributed</c>. The defaults suit production.</summary>
public sealed class DistributedOptions
{
    /// <summary>Prefix of every Redis key and channel this library uses.</summary>
    public string KeyPrefix { get; set; } = "blocks:";

    /// <summary>Lifetime of a leader lease in Redis; renewed every third of it. A crashed leader is replaced
    /// after at most this long (plus one retry interval, a third of it).</summary>
    public TimeSpan LeaderLeaseTtl { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Lifetime of a semaphore permit in Redis; renewed every third of it while held. A permit whose
    /// holder died frees itself after at most this long.</summary>
    public TimeSpan SemaphorePermitTtl { get; set; } = TimeSpan.FromSeconds(60);

    internal string LockKey(string key) => KeyPrefix + "lock:" + key;

    internal string SemaphoreKey(string name) => KeyPrefix + "semaphore:" + name;

    internal string SignalChannel(string channel) => KeyPrefix + "signal:" + channel;
}
