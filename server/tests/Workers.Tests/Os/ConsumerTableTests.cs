using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace Workers.Tests.OsHost;

/// <summary>Os.Worker equals the old os worker: its 13 consumers, its queues and topic (§9.1), its Genesis name.</summary>
public class ConsumerTableTests
{
    public static readonly string[] ConsumedMessages =
    [
        "Tenant", "DisableDomainBindingRequest", "RestoreProjectRequest", "ConfigureDomainRequest",
        "UpdateResourceUsageCommand_Identifier", "CreateUserByEmailPostEvent", "MigrationCompletionEvent",
        "BuiltInNotificationConfigurationChangedEvent", "EmailTemplateCopyCommand", "EmailTemplateDeleteCommand",
        "BlocksAction", "WebhookFanOutRetry", "WebhookDeliveryJob",
    ];

    // Names verbatim; the topic is bound like a queue on RabbitMQ.
    private static readonly string[] Queues =
    [
        "blocks_project_listener",
        "blocks_generic_migration_listener",
        "blocks_data_cleanup_listener",
        "blocks_os_notification_config_listener",
        "blocks_os_email_template_listener",
        "blocks_os_action_webhook_listener",
        "blocks_os_webhook_delivery_listener",
    ];

    private const string Topic = "blocks_migration_topic";

    private static readonly BlocksSecret Rabbit = new() { MessageConnectionString = "amqp://guest:guest@localhost:5672" };
    private static readonly BlocksSecret Azure = new() { MessageConnectionString = "Endpoint=sb://ns.servicebus.windows.net/;SharedAccessKey=y" };

    [Fact]
    public void Genesis_service_name_is_unchanged()
    {
        Os.Worker.Program.ServiceName.Should().Be("blocks-os-worker");
    }

    [Fact]
    public void Consumer_table_is_the_13_consumers_of_the_old_worker()
    {
        using var built = WorkerHostFactory.BuildFor<Os.Worker.Program>();

        var routes = new RoutingTable(built.Services).Routes;

        routes.Keys.Should().BeEquivalentTo(ConsumedMessages);
        routes.Should().HaveCount(13);
    }

    [Fact]
    public void RabbitMq_binds_exactly_the_queues_and_the_topic()
    {
        using var built = WorkerHostFactory.BuildFor<Os.Worker.Program>(messageConnectionString: Rabbit.MessageConnectionString);
        var config = built.MessageConfiguration;

        config.AzureServiceBusConfiguration.Should().BeNull();
        config.RabbitMqConfiguration!.ConsumerSubscriptions.Select(s => s.QueueName)
            .Should().BeEquivalentTo([.. Queues, Topic]);
    }

    [Fact]
    public void AzureServiceBus_binds_exactly_the_queues_and_the_topic()
    {
        using var built = WorkerHostFactory.BuildFor<Os.Worker.Program>(messageConnectionString: Azure.MessageConnectionString);
        var config = built.MessageConfiguration;

        config.RabbitMqConfiguration.Should().BeNull();
        config.AzureServiceBusConfiguration!.Queues.Should().BeEquivalentTo(Queues);
        config.AzureServiceBusConfiguration.Topics.Should().BeEquivalentTo([Topic]);
    }
}
