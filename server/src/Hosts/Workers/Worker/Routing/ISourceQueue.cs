using Blocks.Genesis;

namespace Worker.Routing;

/// <summary>
/// The queue (or Service Bus topic) the message being consumed came from, while its consumer runs. The merged worker
/// routes every message type by it (<see cref="QueueRouter{T}"/>) when more than one selected part has handlers.
/// </summary>
public interface ISourceQueue
{
    /// <summary>The queue or topic name, or null when unknown.</summary>
    string? Current { get; }
}

/// <summary>
/// Reads Genesis's <see cref="MessageContext.Queue"/> (SeliseBlocks.Genesis.OS 4.6.5 and later): the queue a RabbitMQ
/// message was consumed from (not the publish routing key), or the Service Bus queue or topic name (not
/// <c>topic/Subscriptions/&lt;name&gt;</c>). Set by Genesis only while a consumer runs.
/// </summary>
public sealed class GenesisSourceQueue : ISourceQueue
{
    public string? Current => MessageContext.Queue;
}
