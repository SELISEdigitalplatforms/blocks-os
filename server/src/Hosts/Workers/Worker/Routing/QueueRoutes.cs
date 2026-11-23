using System.Collections.Frozen;

namespace Worker.Routing;

/// <summary>Where a message of one type goes when it comes from one queue.</summary>
/// <param name="Module">The part (<c>Worker:Modules</c> name) that binds the queue and handles the type.</param>
/// <param name="Handler">The service type the handler is registered as (its concrete consumer type, or <c>GatedConsumer</c>).</param>
/// <param name="MessageType">The CLR type the handler consumes (differs from the router's only for a wire type, see
/// <see cref="WireMessages"/>).</param>
public sealed record QueueRoute(string Module, Type Handler, Type MessageType);

/// <summary>
/// The routes of one message type, built at composition time: queue or topic name (case-insensitive) to the handler of
/// the part that binds it. A queue missing here carries nothing this process handles for the type.
/// </summary>
public sealed class QueueRoutes<T>
{
    public QueueRoutes(IEnumerable<KeyValuePair<string, QueueRoute>> routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        Routes = routes.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyDictionary<string, QueueRoute> Routes { get; }
}
