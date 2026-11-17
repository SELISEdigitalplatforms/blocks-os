using Blocks.Genesis;
using Identifier.DomainService.Shared;
using LocalizationConstants = Localization.DomainService.Utilities.Constants;

namespace Api.Composition;

/// <summary>
/// The send side of the Api: the Api binds no consumer of its own (the workers do), but declares every queue its areas
/// publish to, as each old Api host did for its own. One line per area; the parts are merged into the one
/// <see cref="MessageConfiguration"/> Genesis takes.
/// </summary>
public static class ApiMessaging
{
    public static MessageConfiguration Configuration(string messageConnectionString) => Merge(
        IdentifierConstants.GetMessageConfiguration(messageConnectionString),
        LocalizationConstants.GetMessageConfiguration(messageConnectionString));

    /// <summary>
    /// One configuration holding every part's RabbitMQ subscriptions or Azure Service Bus queues and topics (the parts of
    /// one call are for the same provider, chosen from the connection string).
    /// </summary>
    public static MessageConfiguration Merge(params MessageConfiguration[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentOutOfRangeException.ThrowIfZero(parts.Length);

        var merged = parts[0];
        foreach (var part in parts.Skip(1))
        {
            if (part.RabbitMqConfiguration is { } rabbit)
            {
                merged.RabbitMqConfiguration ??= new RabbitMqConfiguration();
                // By queue name, first part wins: os is first, so its consuming BindToQueue of blocks_migration_topic is kept
                // over localization's DeclareExchangeOnly of the same queue.
                merged.RabbitMqConfiguration.ConsumerSubscriptions =
                    [.. (merged.RabbitMqConfiguration.ConsumerSubscriptions ?? []).Concat(rabbit.ConsumerSubscriptions ?? [])
                        .GroupBy(s => s.QueueName, StringComparer.Ordinal).Select(g => g.First())];
            }

            if (part.AzureServiceBusConfiguration is { } azure)
            {
                merged.AzureServiceBusConfiguration ??= new AzureServiceBusConfiguration();
                merged.AzureServiceBusConfiguration.Queues =
                    [.. (merged.AzureServiceBusConfiguration.Queues ?? []).Union(azure.Queues ?? [])];
                merged.AzureServiceBusConfiguration.Topics =
                    [.. (merged.AzureServiceBusConfiguration.Topics ?? []).Union(azure.Topics ?? [])];
            }
        }

        return merged;
    }
}
