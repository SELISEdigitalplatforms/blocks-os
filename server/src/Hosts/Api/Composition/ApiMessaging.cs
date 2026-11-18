using Blocks.Genesis;
using DataGateway.DomainService.Models.Constants;
using Identifier.DomainService.Shared;
using Monitor.DomainService.Shared.Utilities;
using LocalizationConstants = Localization.DomainService.Utilities.Constants;
using LogicConstants = Workflow.DomainService.Utils.LogicConstants;

namespace Api.Composition;

/// <summary>
/// The send side of the Api: the Api binds no consumer of its own (the workers do), but declares every queue its areas
/// publish to, as each old Api host did for its own. One line per area; the parts are merged into the one
/// <see cref="MessageConfiguration"/> Genesis takes.
/// </summary>
public static class ApiMessaging
{
    /// <summary>
    /// os (Identifier) first, then localization, data (<c>blocks_uds_import_export_listener</c>,
    /// <c>blocks_storage_listener</c>), monitor (<c>blocks_alert_monitor_config_update_listener</c>) and logic (the old
    /// logic Api's: the trigger, node, import, mail, mail-status and push queues, the schedule registry queue and
    /// <c>blocks_migration_topic1</c>). A queue name declared by more than one part keeps the first part's declaration,
    /// so os's are never changed.
    /// </summary>
    public static MessageConfiguration Configuration(string messageConnectionString) => Merge(
        IdentifierConstants.GetMessageConfiguration(messageConnectionString),
        LocalizationConstants.GetMessageConfiguration(messageConnectionString),
        GraphQlConstant.GetMessageConfiguration(messageConnectionString),
        MonitorConstants.GetApiMessageConfiguration(messageConnectionString),
        LogicConstants.GetMessageConfiguration(messageConnectionString));

    /// <summary>
    /// One configuration holding every part's RabbitMQ subscriptions or Azure Service Bus queues and topics (the parts of
    /// one call are for the same provider, chosen from the connection string). Each part must declare a name once: the
    /// merge dedupes across parts by keeping the first, which would otherwise hide a duplicate inside one part.
    /// </summary>
    public static MessageConfiguration Merge(params MessageConfiguration[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentOutOfRangeException.ThrowIfZero(parts.Length);

        foreach (var part in parts)
        {
            EnsureUnique(part.RabbitMqConfiguration?.ConsumerSubscriptions?.Select(s => s.QueueName), "RabbitMQ queue");
            EnsureUnique(part.AzureServiceBusConfiguration?.Queues, "Azure Service Bus queue");
            EnsureUnique(part.AzureServiceBusConfiguration?.Topics, "Azure Service Bus topic");
        }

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
                    [.. (merged.AzureServiceBusConfiguration.Queues ?? []).Union(azure.Queues ?? [], StringComparer.Ordinal)];
                merged.AzureServiceBusConfiguration.Topics =
                    [.. (merged.AzureServiceBusConfiguration.Topics ?? []).Union(azure.Topics ?? [], StringComparer.Ordinal)];
            }
        }

        return merged;
    }

    private static void EnsureUnique(IEnumerable<string>? names, string kind)
    {
        var duplicates = (names ?? []).GroupBy(n => n, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicates.Count > 0)
        {
            throw new InvalidOperationException($"A message configuration part declares the {kind} name(s) {string.Join(", ", duplicates)} more than once.");
        }
    }
}
