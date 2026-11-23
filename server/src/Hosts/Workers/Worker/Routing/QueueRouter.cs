using System.Reflection;
using System.Text.Json;
using Blocks.Genesis;

namespace Worker.Routing;

/// <summary>
/// The merged worker's only consumer of <typeparamref name="T"/> (Genesis allows one per type name): sends each message to
/// the handler of the part that binds the queue it came from, as the separate workers did by consuming only their own
/// queues (design §3, Task 5 addendum A). On RabbitMQ a message from a queue that was not natively parallel first waits for
/// its part's lane (<see cref="PartLanes"/>). A queue no selected part handles the type from, or a handler that is not
/// registered: logged as a warning and dropped, as Genesis does for a type with no consumer. No source queue at all: logged
/// as an error (Genesis 4.6.5 sets it for every message, so none means a broken adapter) and dropped.
/// </summary>
public sealed class QueueRouter<T>(
    IServiceProvider services, ISourceQueue source, ILogger<QueueRouter<T>> logger, QueueRoutes<T> routes, PartLanes? lanes = null) : IConsumer<T>
{
    private readonly PartLanes _lanes = lanes ?? PartLanes.None;

    public Task Consume(T context)
    {
        var queue = source.Current;
        if (string.IsNullOrWhiteSpace(queue))
        {
            QueueRouterLog.NoQueue(logger, typeof(T).Name);
            return Task.CompletedTask;
        }

        if (!routes.Routes.TryGetValue(queue, out var route))
        {
            QueueRouterLog.NoRoute(logger, typeof(T).Name, queue);
            return Task.CompletedTask;
        }

        var handler = services.GetService(route.Handler);
        if (handler is null)
        {
            QueueRouterLog.NoHandler(logger, typeof(T).Name, queue, route.Handler.FullName, route.Module);
            return Task.CompletedTask;
        }

        var lane = _lanes.For(route.Module, queue);
        return lane is null ? Dispatch(handler, route, context) : InLane(lane, handler, route, context);
    }

    private static async Task InLane(SemaphoreSlim lane, object handler, QueueRoute route, T context)
    {
        await lane.WaitAsync();
        try
        {
            await Dispatch(handler, route, context);
        }
        finally
        {
            lane.Release();
        }
    }

    private static Task Dispatch(object handler, QueueRoute route, T context)
    {
        if (route.MessageType == typeof(T))
            return ((IConsumer<T>)handler).Consume(context);

        // A wire type: the body as received, read again into the handler's own type (as Genesis would have).
        var message = JsonSerializer.Deserialize(JsonSerializer.Serialize(context, typeof(T)), route.MessageType);
        var consume = typeof(IConsumer<>).MakeGenericType(route.MessageType).GetMethod(nameof(IConsumer<T>.Consume))!;
        return (Task)consume.Invoke(handler, BindingFlags.DoNotWrapExceptions, binder: null, [message], culture: null)!;
    }
}

internal static partial class QueueRouterLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "{MessageType} dropped: the queue it came from is unknown")]
    public static partial void NoQueue(ILogger logger, string messageType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{MessageType} from {Queue} dropped: no part in this process handles it from that queue")]
    public static partial void NoRoute(ILogger logger, string messageType, string queue);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{MessageType} from {Queue} dropped: handler {Handler} of {Module} is not registered")]
    public static partial void NoHandler(ILogger logger, string messageType, string queue, string? handler, string module);
}
