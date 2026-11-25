using System.Collections.Concurrent;
using System.Collections.Frozen;
using Blocks.Genesis;

namespace Worker.Routing;

/// <summary>
/// One lane per part on RabbitMQ (ruling R11). Genesis's RabbitMQ worker takes deliveries from the process's one channel
/// one at a time, unless a subscription runs in parallel (then each is started and not awaited). Merged as they come,
/// every part's serial queues would share that one line: a translate-all would hold up webhooks, triggers, mail and
/// monitor alike, which the nine separate hosts never did. So the merged configuration runs every consumed subscription in
/// parallel (<see cref="RunSideBySide"/>), and <see cref="QueueRouter{T}"/> puts a message from a queue that was not
/// natively parallel into its part's lane: each part still takes one such message at a time, as its old host did, and
/// parts run side by side. Natively parallel queues (logic's node queues, which logic's own node lanes order) take no lane.
/// On Service Bus the old hosts already ran concurrently, so there are no lanes (<see cref="None"/>).
/// </summary>
public sealed class PartLanes
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _lanes = new(StringComparer.Ordinal);
    private readonly FrozenSet<string> _nativelyParallel;

    /// <param name="nativelyParallelQueues">The queues whose subscription ran in parallel before the merge.</param>
    public PartLanes(IEnumerable<string> nativelyParallelQueues)
        : this(enabled: true, nativelyParallelQueues)
    {
    }

    private PartLanes(bool enabled, IEnumerable<string> nativelyParallelQueues)
    {
        ArgumentNullException.ThrowIfNull(nativelyParallelQueues);
        Enabled = enabled;
        _nativelyParallel = nativelyParallelQueues.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>No lanes: every message runs as soon as the transport hands it over (Service Bus).</summary>
    public static PartLanes None { get; } = new(enabled: false, []);

    public bool Enabled { get; }

    public IReadOnlySet<string> NativelyParallelQueues => _nativelyParallel;

    /// <summary>
    /// The lane a message of <paramref name="module"/> from <paramref name="queue"/> waits for, or null when it runs
    /// straight away (no lanes, or a natively parallel queue).
    /// </summary>
    public SemaphoreSlim? For(string module, string queue) =>
        !Enabled || _nativelyParallel.Contains(queue) ? null : _lanes.GetOrAdd(module, _ => new SemaphoreSlim(1, 1));

    /// <summary>The lanes for <paramref name="merged"/>: on for RabbitMQ (remembering its natively parallel queues), else none.</summary>
    public static PartLanes For(MessageConfiguration merged)
    {
        ArgumentNullException.ThrowIfNull(merged);
        return merged.RabbitMqConfiguration is { } rabbit
            ? new PartLanes(rabbit.ConsumerSubscriptions.Where(s => !s.IsDeclareOnly && s.ParallelProcessing).Select(s => s.QueueName))
            : None;
    }

    /// <summary>
    /// <paramref name="merged"/> with every consumed RabbitMQ subscription run in parallel and every other property as it
    /// was; declared-only subscriptions and Service Bus are left as they are.
    /// </summary>
    public static MessageConfiguration RunSideBySide(MessageConfiguration merged)
    {
        ArgumentNullException.ThrowIfNull(merged);
        if (merged.RabbitMqConfiguration is not { } rabbit)
            return merged;

        return new MessageConfiguration
        {
            Connection = merged.Connection,
            ServiceName = merged.ServiceName,
            AzureServiceBusConfiguration = merged.AzureServiceBusConfiguration,
            RabbitMqConfiguration = new RabbitMqConfiguration
            {
                MessageTtlSeconds = rabbit.MessageTtlSeconds,
                ConsumerSubscriptions = [.. rabbit.ConsumerSubscriptions.Select(s => s.IsDeclareOnly || s.ParallelProcessing ? s : new ConsumerSubscription(
                    s.QueueName, s.ExchangeName, s.PrefetchCount, parallelProcessing: true, s.ExchangeType, s.RoutingKey,
                    s.ShouldBypassAuthorization, s.Durable, s.IsDeclareOnly))],
            },
        };
    }
}
