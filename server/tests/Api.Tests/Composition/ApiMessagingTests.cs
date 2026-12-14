using Api.Composition;
using Blocks.Genesis;
using DataGateway.DomainService.Models.Constants;
using FluentAssertions;
using Identifier.DomainService.Shared;
using Monitor.DomainService.Shared.Utilities;
using LocalizationConstants = Localization.DomainService.Utilities.Constants;
using LogicConstants = Workflow.DomainService.Utils.LogicConstants;

namespace Api.Tests.Composition;

/// <summary>
/// The Api's send side: one <see cref="MessageConfiguration"/> declaring the queues of os (Identifier), localization,
/// data, monitor and logic, in that order, each queue once, os's own declarations unchanged.
/// </summary>
public sealed class ApiMessagingTests
{
    private const string Rabbit = "amqp://guest:guest@localhost:5672";
    private const string Azure = "Endpoint=sb://x.servicebus.windows.net/;SharedAccessKeyName=a;SharedAccessKey=b";

    private static readonly string[] DataQueues = [GraphQlConstant.DataGatewayQueueName, GraphQlConstant.StorageQueueName];
    private static readonly string[] MonitorQueues = [MonitorConstants.MonitorConfigurationUpdateQueue];

    [Fact]
    public void Os_declares_each_queue_once_before_the_merge()
    {
        // The merge keeps the first declaration of a name; a duplicate inside os's own list would be hidden by it.
        IdentifierConstants.GetMessageConfiguration(Rabbit).RabbitMqConfiguration!.ConsumerSubscriptions
            .Select(s => s.QueueName).Should().OnlyHaveUniqueItems();
        var azure = IdentifierConstants.GetMessageConfiguration(Azure).AzureServiceBusConfiguration!;
        azure.Queues.Should().OnlyHaveUniqueItems();
        (azure.Topics ?? []).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Every_os_queue_is_unchanged_on_RabbitMQ()
    {
        var merged = ApiMessaging.Configuration(Rabbit).RabbitMqConfiguration!.ConsumerSubscriptions.ToList();
        var os = IdentifierConstants.GetMessageConfiguration(Rabbit).RabbitMqConfiguration!.ConsumerSubscriptions.ToList();

        foreach (var expected in os)
        {
            var kept = merged.Single(s => s.QueueName == expected.QueueName);
            foreach (var property in typeof(ConsumerSubscription).GetProperties())
            {
                property.GetValue(kept).Should().Be(property.GetValue(expected), $"{expected.QueueName}.{property.Name}");
            }
        }

        merged.Take(os.Count).Select(s => s.QueueName).Should().Equal(os.Select(s => s.QueueName), "os comes first");
    }

    [Fact]
    public void Every_os_queue_and_topic_is_kept_on_Azure()
    {
        var merged = ApiMessaging.Configuration(Azure).AzureServiceBusConfiguration!;
        var os = IdentifierConstants.GetMessageConfiguration(Azure).AzureServiceBusConfiguration!;

        merged.Queues.Should().StartWith(os.Queues, "os comes first");
        merged.Topics.Should().Contain(os.Topics ?? []);
    }

    [Fact]
    public void Data_and_monitor_queues_are_declared_on_RabbitMQ_and_Azure()
    {
        var rabbit = ApiMessaging.Configuration(Rabbit).RabbitMqConfiguration!.ConsumerSubscriptions.Select(s => s.QueueName).ToList();
        rabbit.Should().Contain(DataQueues).And.Contain(MonitorQueues);

        var azure = ApiMessaging.Configuration(Azure).AzureServiceBusConfiguration!.Queues;
        azure.Should().Contain(DataQueues).And.Contain(MonitorQueues);
    }

    [Fact]
    public void Parts_merge_in_order_os_localization_data_monitor_without_duplicates()
    {
        foreach (var connection in new[] { Rabbit, Azure })
        {
            var expected = new[]
            {
                IdentifierConstants.GetMessageConfiguration(connection),
                LocalizationConstants.GetMessageConfiguration(connection),
                GraphQlConstant.GetMessageConfiguration(connection),
                MonitorConstants.GetApiMessageConfiguration(connection),
                LogicConstants.GetMessageConfiguration(connection),
            }.SelectMany(Names).Distinct(StringComparer.Ordinal).ToList();

            var merged = Names(ApiMessaging.Configuration(connection)).ToList();

            merged.Should().OnlyHaveUniqueItems(connection);
            merged.Should().Equal(expected, "first declaration wins, os first, then localization, data, monitor and logic");
        }

        static IEnumerable<string> Names(MessageConfiguration c) =>
            c.RabbitMqConfiguration?.ConsumerSubscriptions.Select(s => s.QueueName) ?? c.AzureServiceBusConfiguration!.Queues;
    }

    /// <summary>
    /// logic's queues as the old logic Api declared them (its <c>GetMessageConfiguration</c>, the schedule registry queue
    /// included), names verbatim: the trigger, node, import, mail, mail-status and push queues and
    /// <c>blocks_migration_topic1</c>.
    /// </summary>
    [Fact]
    public void Logic_queues_and_topic_are_declared_on_RabbitMQ_and_Azure()
    {
        string[] logic =
        [
            "blocks_workflow_email_trigger_listener", "blocks_logic_workflow_data_trigger_listener",
            "blocks_logic_action_workflow_listener", "blocks_logic_action_function_listener",
            "blocks_logic_workflow_scheduler_trigger_listener", "blocks_logic_workflow_error_trigger_listener",
            "blocks_logic_workflow_import_listener", "blocks_logic_data_transfer_listener", "blocks_email_listener", "blocks_mail_status_listener",
            "blocks_notification_push_listener", "blcoks_logic_scheduler_job_registry_listener",
            "blocks_logic_workflow_node_execute_listener", "blocks_logic_workflow_node_execute_listener_00",
            "blocks_logic_workflow_node_execute_listener_15",
        ];

        var rabbit = ApiMessaging.Configuration(Rabbit).RabbitMqConfiguration!.ConsumerSubscriptions.Select(s => s.QueueName).ToList();
        rabbit.Should().Contain(logic).And.Contain("blocks_migration_topic1");

        var azure = ApiMessaging.Configuration(Azure).AzureServiceBusConfiguration!;
        azure.Queues.Should().Contain(logic);
        azure.Topics.Should().Contain("blocks_migration_topic1");
    }

    [Fact]
    public void A_part_that_declares_a_queue_twice_is_refused()
    {
        var twice = new MessageConfiguration
        {
            RabbitMqConfiguration = new RabbitMqConfiguration
            {
                ConsumerSubscriptions = [ConsumerSubscription.BindToQueue("q"), ConsumerSubscription.BindToQueue("q")],
            },
        };

        var merge = () => ApiMessaging.Merge(IdentifierConstants.GetMessageConfiguration(Rabbit), twice);
        merge.Should().Throw<InvalidOperationException>().WithMessage("*q*");

        var first = () => ApiMessaging.Merge(twice, IdentifierConstants.GetMessageConfiguration(Rabbit));
        first.Should().Throw<InvalidOperationException>().WithMessage("*q*");
    }
}
