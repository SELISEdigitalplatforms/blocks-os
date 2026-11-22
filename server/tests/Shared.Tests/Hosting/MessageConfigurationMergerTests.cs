using Blocks.Genesis;
using Blocks.Hosting.Workers;
using FluentAssertions;

namespace Shared.Tests.Hosting;

public class MessageConfigurationMergerTests
{
    private static readonly IReadOnlySet<string> _none = new HashSet<string>();

    private static MessageConfiguration Rabbit(int ttl, params string[] queues) => new()
    {
        RabbitMqConfiguration = new RabbitMqConfiguration
        {
            MessageTtlSeconds = ttl,
            ConsumerSubscriptions = [.. queues.Select(q => ConsumerSubscription.BindToQueue(q))],
        },
    };

    private static MessageConfiguration Bus(int calls, string[] queues, string[] topics) => new()
    {
        AzureServiceBusConfiguration = new AzureServiceBusConfiguration
        {
            Queues = [.. queues],
            Topics = [.. topics],
            MaxConcurrentCalls = calls,
        },
    };

    private static IReadOnlySet<string> Set(params string[] values) => new HashSet<string>(values);

    [Fact]
    public void Merge_binds_a_shared_queue_once()
    {
        var a = Rabbit(10, "own_a", "notification_push");
        var b = Rabbit(10, "notification_push", "own_b");

        var merged = MessageConfigurationMerger.Merge([(a, Set("notification_push")), (b, _none)], 0);

        var subs = merged.RabbitMqConfiguration!.ConsumerSubscriptions;
        subs.Select(s => s.QueueName).Should().Equal("own_a", "notification_push", "own_b");
        subs.Single(s => s.QueueName == "notification_push").IsDeclareOnly.Should().BeFalse();
    }

    [Fact]
    public void Merge_turns_declare_only_queues_into_declarations()
    {
        var a = Rabbit(10, "blocks_migration_topic1", "own_a");
        var b = Rabbit(10, "own_b");

        var merged = MessageConfigurationMerger.Merge([(a, Set("blocks_migration_topic1")), (b, _none)], 0);

        var subs = merged.RabbitMqConfiguration!.ConsumerSubscriptions;
        subs.Single(s => s.QueueName == "blocks_migration_topic1").IsDeclareOnly.Should().BeTrue();
        subs.Single(s => s.QueueName == "own_a").IsDeclareOnly.Should().BeFalse();
    }

    [Fact]
    public void Merge_keeps_part_order_so_the_last_part_stays_last()
    {
        var scheduler = Rabbit(10, "schedule");
        var logic = Rabbit(10, "node_1", "node_2");

        var merged = MessageConfigurationMerger.Merge([(scheduler, _none), (logic, _none)], 1);

        merged.RabbitMqConfiguration!.ConsumerSubscriptions.Select(s => s.QueueName)
            .Should().Equal("schedule", "node_1", "node_2");
    }

    [Fact]
    public void Merge_takes_process_settings_from_the_named_part()
    {
        var scheduler = Bus(1, ["schedule"], []);
        var logic = Bus(40, ["node"], ["topic"]);
        logic.RabbitMqConfiguration = new RabbitMqConfiguration { MessageTtlSeconds = 77, ConsumerSubscriptions = [] };
        scheduler.RabbitMqConfiguration = new RabbitMqConfiguration { MessageTtlSeconds = 5, ConsumerSubscriptions = [] };

        var merged = MessageConfigurationMerger.Merge([(scheduler, _none), (logic, _none)], 1);

        merged.AzureServiceBusConfiguration!.MaxConcurrentCalls.Should().Be(40);
        merged.AzureServiceBusConfiguration.Queues.Should().BeEquivalentTo(["schedule", "node"]);
        merged.AzureServiceBusConfiguration.Topics.Should().BeEquivalentTo(["topic"]);
        merged.RabbitMqConfiguration!.MessageTtlSeconds.Should().Be(77);
    }

    [Fact]
    public void Merge_leaves_out_service_bus_queues_and_topics_that_every_part_only_declares()
    {
        // As mailboxsync, which binds logic's queues and topic only to declare them.
        var declaring = Bus(5, ["logic_queue", "own_queue"], ["logic_topic"]);
        var other = Bus(5, ["other_queue"], []);

        var merged = MessageConfigurationMerger.Merge([(declaring, Set("logic_queue", "logic_topic")), (other, _none)], 0);

        merged.AzureServiceBusConfiguration!.Queues.Should().Equal("own_queue", "other_queue");
        merged.AzureServiceBusConfiguration.Topics.Should().BeEmpty();
    }

    [Fact]
    public void Merge_keeps_a_service_bus_queue_another_part_consumes()
    {
        var declaring = Bus(5, ["logic_queue"], ["logic_topic"]);
        var logic = Bus(40, ["logic_queue"], ["logic_topic"]);

        var merged = MessageConfigurationMerger.Merge([(declaring, Set("logic_queue", "logic_topic")), (logic, _none)], 1);

        merged.AzureServiceBusConfiguration!.Queues.Should().Equal("logic_queue");
        merged.AzureServiceBusConfiguration.Topics.Should().Equal("logic_topic");
    }
    [Fact]
    public void Merge_does_not_count_a_natively_declare_only_subscription_as_consuming()
    {
        // Localization declares the migration exchange's queue only (IsDeclareOnly), without listing it in its
        // declare-only set; os, later, consumes it with its own settings.
        var a = new MessageConfiguration
        {
            RabbitMqConfiguration = new RabbitMqConfiguration
            {
                ConsumerSubscriptions = [ConsumerSubscription.DeclareExchangeOnly(exchangeName: "migration_topic", queueName: "migration_queue")],
            },
        };
        var b = new MessageConfiguration
        {
            RabbitMqConfiguration = new RabbitMqConfiguration
            {
                ConsumerSubscriptions = [new ConsumerSubscription("migration_queue", string.Empty, 3)],
            },
        };

        var merged = MessageConfigurationMerger.Merge([(a, _none), (b, _none)], 0);

        var subscription = merged.RabbitMqConfiguration!.ConsumerSubscriptions.Should().ContainSingle().Which;
        subscription.IsDeclareOnly.Should().BeFalse();
        subscription.ExchangeName.Should().BeEmpty();
        subscription.PrefetchCount.Should().Be(3);
    }

    [Fact]
    public void Merge_keeps_a_queue_every_part_declares_natively_as_declared_only()
    {
        var a = new MessageConfiguration
        {
            RabbitMqConfiguration = new RabbitMqConfiguration
            {
                ConsumerSubscriptions = [ConsumerSubscription.DeclareExchangeOnly(exchangeName: "migration_topic", queueName: "migration_queue")],
            },
        };

        var merged = MessageConfigurationMerger.Merge([(a, _none), (Rabbit(10, "own_b"), _none)], 0);

        merged.RabbitMqConfiguration!.ConsumerSubscriptions.Single(s => s.QueueName == "migration_queue").IsDeclareOnly.Should().BeTrue();
    }
}
