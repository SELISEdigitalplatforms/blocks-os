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
/// The default <see cref="ISourceQueue"/> until the Genesis release with <c>MessageContext.Queue</c> (blocks-genesis-net
/// PR #213) is in: it knows no queue, so <see cref="SourceQueueCheck"/> stops the host at start rather than let every
/// message be dropped. Task 5c replaces it with one that reads <c>MessageContext.Queue</c>.
/// </summary>
public sealed class UnavailableSourceQueue : ISourceQueue
{
    public const string Message =
        "Worker needs SeliseBlocks.Genesis.OS with MessageContext.Queue (PR blocks-genesis-net#213); see Task 5c";

    public string? Current => null;
}
