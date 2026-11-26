using Blocks.Genesis;

namespace Blocks.Hosting.Workers;

/// <summary>Merges the message configurations of several worker parts into the one a composed process hands to Genesis.</summary>
public static class MessageConfigurationMerger
{
    /// <summary>
    /// RabbitMQ subscriptions keep part order and are de-duplicated by queue name: the first part that consumes a queue
    /// (does not list it in its declare-only set, and its subscription is not <c>IsDeclareOnly</c>) decides its settings;
    /// a queue no part consumes is declared only.
    /// Service Bus queues and topics are unioned, keeping only those some part consumes (does not list in its declare-only
    /// set): Genesis starts a processor for every Service Bus entity it is given, and a process must not take messages
    /// for a part that only declares them (mailboxsync and logic's queues). Numeric settings, <c>Connection</c>, <c>ServiceName</c> and the
    /// RabbitMQ message TTL come from <c>parts[processSettingsFrom]</c>.
    /// </summary>
    public static MessageConfiguration Merge(
        IReadOnlyList<(MessageConfiguration Configuration, IReadOnlySet<string> DeclareOnly)> parts, int processSettingsFrom)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentOutOfRangeException.ThrowIfNegative(processSettingsFrom);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(processSettingsFrom, parts.Count);

        var process = parts[processSettingsFrom].Configuration;
        var merged = new MessageConfiguration { Connection = process.Connection, ServiceName = process.ServiceName };

        var rabbit = MergeRabbit(parts, process);
        if (rabbit is not null)
            merged.RabbitMqConfiguration = rabbit;

        var bus = MergeServiceBus(parts, process);
        if (bus is not null)
            merged.AzureServiceBusConfiguration = bus;

        return merged;
    }

    private static RabbitMqConfiguration? MergeRabbit(
        IReadOnlyList<(MessageConfiguration Configuration, IReadOnlySet<string> DeclareOnly)> parts, MessageConfiguration process)
    {
        if (parts.All(p => p.Configuration.RabbitMqConfiguration is null))
            return null;

        var order = new List<string>();
        var chosen = new Dictionary<string, ConsumerSubscription>(StringComparer.Ordinal);
        var consumed = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (configuration, declareOnly) in parts)
        {
            foreach (var subscription in configuration.RabbitMqConfiguration?.ConsumerSubscriptions ?? [])
            {
                var queue = subscription.QueueName;
                if (!chosen.ContainsKey(queue))
                    order.Add(queue);

                // A subscription the part itself marks declare-only (IsDeclareOnly) does not consume either.
                var consumes = !declareOnly.Contains(queue) && !subscription.IsDeclareOnly;
                if (!chosen.ContainsKey(queue) || (consumes && !consumed.Contains(queue)))
                    chosen[queue] = subscription;
                if (consumes)
                    consumed.Add(queue);
            }
        }

        var subscriptions = order.Select(queue =>
        {
            var subscription = chosen[queue];
            return consumed.Contains(queue) || subscription.IsDeclareOnly ? subscription : AsDeclareOnly(subscription);
        }).ToList();

        var processRabbit = process.RabbitMqConfiguration
            ?? parts.Select(p => p.Configuration.RabbitMqConfiguration).First(r => r is not null)!;
        return new RabbitMqConfiguration { ConsumerSubscriptions = subscriptions, MessageTtlSeconds = processRabbit.MessageTtlSeconds };
    }

    private static ConsumerSubscription AsDeclareOnly(ConsumerSubscription s) => new(
        s.QueueName, s.ExchangeName, s.PrefetchCount, s.ParallelProcessing, s.ExchangeType, s.RoutingKey,
        s.ShouldBypassAuthorization, s.Durable, isDeclareOnly: true);

    private static AzureServiceBusConfiguration? MergeServiceBus(
        IReadOnlyList<(MessageConfiguration Configuration, IReadOnlySet<string> DeclareOnly)> parts, MessageConfiguration process)
    {
        var buses = parts.Select(p => p.Configuration.AzureServiceBusConfiguration).Where(b => b is not null).ToList();
        if (buses.Count == 0)
            return null;

        var source = process.AzureServiceBusConfiguration ?? buses[0]!;
        return new AzureServiceBusConfiguration
        {
            Queues = Consumed(parts, b => b.Queues),
            Topics = Consumed(parts, b => b.Topics),
            QueueMaxSizeInMegabytes = source.QueueMaxSizeInMegabytes,
            QueueMaxDeliveryCount = source.QueueMaxDeliveryCount,
            QueuePrefetchCount = source.QueuePrefetchCount,
            QueueDefaultMessageTimeToLive = source.QueueDefaultMessageTimeToLive,
            TopicPrefetchCount = source.TopicPrefetchCount,
            TopicMaxSizeInMegabytes = source.TopicMaxSizeInMegabytes,
            TopicDefaultMessageTimeToLive = source.TopicDefaultMessageTimeToLive,
            TopicSubscriptionMaxDeliveryCount = source.TopicSubscriptionMaxDeliveryCount,
            TopicSubscriptionDefaultMessageTimeToLive = source.TopicSubscriptionDefaultMessageTimeToLive,
            MaxConcurrentCalls = source.MaxConcurrentCalls,
            MaxMessageProcessingTimeInMinutes = source.MaxMessageProcessingTimeInMinutes,
            MessageLockRenewalIntervalSeconds = source.MessageLockRenewalIntervalSeconds,
        };
    }

    /// <summary>The entities the parts list, in part order and once each, that at least one part does not only declare.</summary>
    private static List<string> Consumed(
        IReadOnlyList<(MessageConfiguration Configuration, IReadOnlySet<string> DeclareOnly)> parts,
        Func<AzureServiceBusConfiguration, IEnumerable<string>?> entities)
    {
        var listed = parts.Select(p => (Names: p.Configuration.AzureServiceBusConfiguration is { } bus ? entities(bus) ?? [] : [], p.DeclareOnly)).ToList();
        var consumed = new HashSet<string>(
            listed.SelectMany(p => p.Names.Where(name => !p.DeclareOnly.Contains(name))), StringComparer.OrdinalIgnoreCase);
        return [.. listed.SelectMany(p => p.Names).Distinct(StringComparer.OrdinalIgnoreCase).Where(consumed.Contains)];
    }
}
