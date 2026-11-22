using Blocks.Genesis;
using Blocks.Hosting.Workers;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Worker.Routing;

/// <summary>One message type a part handles, and the service type its handler is registered as.</summary>
public sealed record PartHandler(Type MessageType, Type Handler);

/// <summary>
/// What one part registered in the merged container: its descriptors as the part added them (before
/// <c>AddWithAreaView</c> rewrote any), the ones that were rewritten to read the part's area view (each to the factory
/// descriptor that replaced it), and its handlers.
/// </summary>
public sealed record PartRegistrations(
    IWorkerPart Part,
    IReadOnlyList<ServiceDescriptor> Registered,
    IReadOnlyDictionary<ServiceDescriptor, ServiceDescriptor> RewrittenWithView,
    IReadOnlyList<PartHandler> Handlers);

/// <summary>
/// Puts a <see cref="QueueRouter{T}"/> in front of every message type the merged worker consumes (Task 5 addendum A).
/// Genesis's RoutingTable routes each type registration that implements <c>IConsumer&lt;T&gt;</c> and refuses two for
/// one type name, so: each part's handlers are taken out as factory registrations (invisible to the RoutingTable), and
/// one router per type name is the only type registration left.
/// </summary>
internal static class QueueRouting
{
    /// <summary>
    /// The type registrations added since <paramref name="before"/> whose implementation consumes a message type become
    /// factory registrations of the same lifetime, as their implementation type (or their own service type when that is
    /// not <c>IConsumer&lt;T&gt;</c>), built with the part's view when they take <see cref="IConfiguration"/> (as the
    /// separate worker, which lifted its area, gave them). The four shared handlers and the gated heavy consumers'
    /// <c>GatedConsumer</c> are taken the same way (the heavy consumers' inner consumers are factories already).
    /// </summary>
    public static IReadOnlyList<PartHandler> TakeHandlers(IServiceCollection services, IReadOnlySet<ServiceDescriptor> before, IConfiguration view)
    {
        var handlers = new List<PartHandler>();
        for (var index = 0; index < services.Count; index++)
        {
            var descriptor = services[index];
            if (before.Contains(descriptor) || descriptor.IsKeyedService || descriptor.ImplementationType is not { } implementation)
                continue;

            var messageTypes = ConsumedTypes(implementation);
            if (messageTypes.Count == 0)
                continue;

            var serviceType = IsConsumer(descriptor.ServiceType) ? implementation : descriptor.ServiceType;
            object[] arguments = TakesConfiguration(implementation) ? [view] : [];
            services[index] = new ServiceDescriptor(
                serviceType, sp => ActivatorUtilities.CreateInstance(sp, implementation, arguments), descriptor.Lifetime);
            handlers.AddRange(messageTypes.Select(t => new PartHandler(t, serviceType)));
        }

        return handlers;
    }

    /// <summary>
    /// The queues and topics a part consumes in <paramref name="secret"/>'s broker: what it binds minus what it only
    /// declares. A part owns these for the types it has a handler for.
    /// </summary>
    public static IReadOnlySet<string> ConsumedQueues(IWorkerPart part, IBlocksSecret secret)
    {
        var configuration = part.CreateMessageConfiguration(secret);
        var queues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var subscription in configuration.RabbitMqConfiguration?.ConsumerSubscriptions ?? [])
        {
            if (!subscription.IsDeclareOnly)
                queues.Add(subscription.QueueName);
        }

        queues.UnionWith(configuration.AzureServiceBusConfiguration?.Queues ?? []);
        queues.UnionWith(configuration.AzureServiceBusConfiguration?.Topics ?? []);
        queues.ExceptWith(part.DeclareOnlyQueues);
        return queues;
    }

    /// <summary>
    /// Registers one <see cref="QueueRouter{T}"/> (a type registration, so the RoutingTable sees it) and its
    /// <see cref="QueueRoutes{T}"/> per message type name. Fails when two parts would handle one type from the same
    /// queue, or when two parts handle different CLR types of one name that has no wire type
    /// (<see cref="WireMessages"/>). Returns the number of routers.
    /// </summary>
    public static int AddRouters(IServiceCollection services, IReadOnlyList<(IWorkerPart Part, IReadOnlySet<string> Queues, IReadOnlyList<PartHandler> Handlers)> parts)
    {
        var byName = parts
            .SelectMany(p => p.Handlers.Select(handler => (p.Part, p.Queues, Handler: handler)))
            .GroupBy(h => h.Handler.MessageType.Name, StringComparer.Ordinal)
            .ToList();

        foreach (var name in byName)
        {
            var messageType = RouterType(name.Key, [.. name.Select(h => (h.Part, h.Handler))]);
            var routes = new Dictionary<string, QueueRoute>(StringComparer.OrdinalIgnoreCase);
            foreach (var (part, queues, handler) in name)
            {
                foreach (var queue in queues)
                {
                    if (routes.TryGetValue(queue, out var taken))
                    {
                        throw new InvalidOperationException(
                            $"{name.Key} from {queue} would be handled by both {taken.Module} ({taken.Handler.FullName}) and " +
                            $"{part.Module} ({handler.Handler.FullName}); one process can take it from that queue only once.");
                    }

                    routes[queue] = new QueueRoute(part.Module, handler.Handler, handler.MessageType);
                }
            }

            var routesType = typeof(QueueRoutes<>).MakeGenericType(messageType);
            services.AddSingleton(routesType, Activator.CreateInstance(routesType, [routes.ToList()])!);
            services.AddSingleton(typeof(IConsumer<>).MakeGenericType(messageType), typeof(QueueRouter<>).MakeGenericType(messageType));
        }

        if (byName.Count > 0)
        {
            services.TryAddSingleton<ISourceQueue, UnavailableSourceQueue>();
            // First, so it starts (and stops the host) before any other hosted service, Genesis's message workers included.
            services.Insert(0, ServiceDescriptor.Singleton<IHostedService, SourceQueueCheck>());
        }

        return byName.Count;
    }

    /// <summary>The CLR type Genesis deserializes a message of this name into: the handlers' one type, or a wire type.</summary>
    private static Type RouterType(string name, IReadOnlyList<(IWorkerPart Part, PartHandler Handler)> handlers)
    {
        var types = handlers.Select(h => h.Handler.MessageType).Distinct().ToList();
        if (types.Count == 1)
            return types[0];

        if (WireMessages.ByName.TryGetValue(name, out var wire))
            return wire;

        var described = types.Select(t => $"{t.FullName} ({string.Join(", ", handlers.Where(h => h.Handler.MessageType == t).Select(h => h.Part.Module).Distinct())})");
        throw new InvalidOperationException(
            $"Message type name {name} is consumed as {string.Join(" and ", described)}. Genesis routes by type name, so the " +
            $"router needs a wire type of that name (WireMessages).");
    }

    private static bool IsConsumer(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IConsumer<>);

    private static List<Type> ConsumedTypes(Type implementation) =>
        [.. implementation.GetInterfaces().Where(IsConsumer).Select(i => i.GetGenericArguments()[0])];

    private static bool TakesConfiguration(Type implementation) =>
        implementation.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(IConfiguration)));
}
