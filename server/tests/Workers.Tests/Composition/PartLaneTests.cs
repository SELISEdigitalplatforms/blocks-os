using System.Collections.Concurrent;
using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Worker.Routing;

namespace Workers.Tests.Composition;

/// <summary>
/// On RabbitMQ Genesis takes one delivery at a time from the process's one channel unless a subscription runs in parallel.
/// The merged worker runs every consumed subscription in parallel and puts each part's own non-parallel queues in one
/// lane per part, so parts run side by side and each part still takes one message at a time, as the nine separate hosts
/// did (ruling R11). Natively parallel queues (logic's node queues) take no lane; on Service Bus there are no lanes.
/// </summary>
public class PartLaneTests
{
    private const string Rabbit = WorkerHostFactory.RabbitConnection;
    private const string ServiceBus = "Endpoint=sb://ns.servicebus.windows.net/;SharedAccessKey=y";

    [Fact]
    public async Task Slow_handler_of_one_part_does_not_delay_another_part()
    {
        var (router, source, handler, provider) = Router(new PartLanes([]));
        await using var _ = provider;

        source.Current = "queue_a1";
        var slow = router.Consume(new RouterTests.TestMessage("slow-a"));
        source.Current = "queue_b";
        var other = router.Consume(new RouterTests.TestMessage("fast-b"));

        other.IsCompleted.Should().BeTrue("part b has a lane of its own");
        slow.IsCompleted.Should().BeFalse();
        handler.Release.SetResult();
        await slow;
        handler.Started.Should().Equal("slow-a", "fast-b");
    }

    [Fact]
    public async Task Serial_queues_of_one_part_take_one_message_at_a_time()
    {
        var (router, source, handler, provider) = Router(new PartLanes([]));
        await using var _ = provider;

        source.Current = "queue_a1";
        var first = router.Consume(new RouterTests.TestMessage("slow-1"));
        source.Current = "queue_a2";
        var second = router.Consume(new RouterTests.TestMessage("fast-2"));

        second.IsCompleted.Should().BeFalse("queue_a2 belongs to the same part as queue_a1");
        handler.Started.Should().Equal("slow-1");
        handler.Release.SetResult();
        await Task.WhenAll(first, second);
        handler.Started.Should().Equal("slow-1", "fast-2");
    }

    [Fact]
    public async Task Natively_parallel_queue_does_not_take_its_parts_lane()
    {
        var (router, source, handler, provider) = Router(new PartLanes(["queue_a_parallel"]));
        await using var _ = provider;

        source.Current = "queue_a1";
        var serial = router.Consume(new RouterTests.TestMessage("slow-1"));
        source.Current = "queue_a_parallel";
        var parallel = router.Consume(new RouterTests.TestMessage("fast-p"));

        parallel.IsCompleted.Should().BeTrue("a natively parallel queue keeps its own concurrency");
        handler.Release.SetResult();
        await serial;
    }

    [Fact]
    public async Task Without_lanes_messages_of_one_part_run_side_by_side()
    {
        var (router, source, handler, provider) = Router(PartLanes.None);
        await using var _ = provider;

        source.Current = "queue_a1";
        var first = router.Consume(new RouterTests.TestMessage("slow-1"));
        source.Current = "queue_a2";
        var second = router.Consume(new RouterTests.TestMessage("fast-2"));

        second.IsCompleted.Should().BeTrue("Service Bus processes concurrently, as the old hosts did");
        handler.Release.SetResult();
        await first;
    }

    [Fact]
    public async Task Lane_is_freed_when_the_handler_throws()
    {
        var (router, source, handler, provider) = Router(new PartLanes([]));
        await using var _ = provider;

        source.Current = "queue_a1";
        await router.Invoking(r => r.Consume(new RouterTests.TestMessage("throw-1"))).Should().ThrowAsync<InvalidOperationException>();
        var next = router.Consume(new RouterTests.TestMessage("fast-2"));

        next.IsCompleted.Should().BeTrue();
        handler.Started.Should().Equal("throw-1", "fast-2");
    }

    [Fact]
    public void Merged_rabbit_configuration_runs_every_consumed_subscription_in_parallel_and_changes_nothing_else()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Rabbit);

        var parts = global::Worker.WorkerComposition.Parts;
        var plain = Blocks.Hosting.Workers.MessageConfigurationMerger.Merge(
            [.. parts.Select(p => (p.CreateMessageConfiguration(built.Secret), p.DeclareOnlyQueues))], parts.Count - 1);
        var expected = plain.RabbitMqConfiguration!.ConsumerSubscriptions
            .Select(s => s.IsDeclareOnly ? s : Parallel(s))
            .ToList();

        var actual = built.MessageConfiguration.RabbitMqConfiguration!;
        actual.ConsumerSubscriptions.Should().BeEquivalentTo(expected, o => o.WithStrictOrdering());
        actual.ConsumerSubscriptions.Where(s => !s.IsDeclareOnly).Should().OnlyContain(s => s.ParallelProcessing);
        actual.MessageTtlSeconds.Should().Be(plain.RabbitMqConfiguration.MessageTtlSeconds);
        built.MessageConfiguration.Connection.Should().Be(plain.Connection);
        built.MessageConfiguration.AzureServiceBusConfiguration.Should().BeNull();
    }

    [Fact]
    public void Rabbit_host_has_lanes_and_only_logics_node_queues_are_natively_parallel()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Rabbit);

        var lanes = (PartLanes)built.Services.Single(d => d.ServiceType == typeof(PartLanes)).ImplementationInstance!;

        lanes.Enabled.Should().BeTrue();
        var logic = new Logic.Worker.LogicWorkerPart().CreateMessageConfiguration(built.Secret).RabbitMqConfiguration!
            .ConsumerSubscriptions.Where(s => s.ParallelProcessing).Select(s => s.QueueName).ToList();
        logic.Should().HaveCount(17, "logic's node queues");
        lanes.NativelyParallelQueues.Should().BeEquivalentTo(logic);
    }

    [Fact]
    public void Service_bus_host_has_no_lanes_and_keeps_its_configuration()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: ServiceBus);

        var lanes = (PartLanes)built.Services.Single(d => d.ServiceType == typeof(PartLanes)).ImplementationInstance!;

        lanes.Enabled.Should().BeFalse();
        built.MessageConfiguration.RabbitMqConfiguration.Should().BeNull();
    }

    /// <summary>The subscription with parallel processing on and every other property as it was.</summary>
    internal static ConsumerSubscription Parallel(ConsumerSubscription s) => new(
        s.QueueName, s.ExchangeName, s.PrefetchCount, parallelProcessing: true, s.ExchangeType, s.RoutingKey,
        s.ShouldBypassAuthorization, s.Durable, s.IsDeclareOnly);

    /// <summary>Part a binds queue_a1, queue_a2 and queue_a_parallel; part b binds queue_b. One handler serves all.</summary>
    private static (QueueRouter<RouterTests.TestMessage> Router, FakeSourceQueue Source, BlockingHandler Handler, ServiceProvider Provider) Router(PartLanes lanes)
    {
        var provider = new ServiceCollection().AddSingleton<BlockingHandler>().BuildServiceProvider();
        var route = (string module) => new QueueRoute(module, typeof(BlockingHandler), typeof(RouterTests.TestMessage));
        var routes = new QueueRoutes<RouterTests.TestMessage>(
        [
            new("queue_a1", route("a")),
            new("queue_a2", route("a")),
            new("queue_a_parallel", route("a")),
            new("queue_b", route("b")),
        ]);
        var source = new FakeSourceQueue();
        var router = new QueueRouter<RouterTests.TestMessage>(
            provider, source, new RecordingLogger<QueueRouter<RouterTests.TestMessage>>(), routes, lanes);
        return (router, source, provider.GetRequiredService<BlockingHandler>(), provider);
    }

    /// <summary>Records each message as it starts; "slow-*" waits for <see cref="Release"/>, "throw-*" fails.</summary>
    public sealed class BlockingHandler : IConsumer<RouterTests.TestMessage>
    {
        private readonly ConcurrentQueue<string> _started = new();

        public IReadOnlyList<string> Started => [.. _started];

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task Consume(RouterTests.TestMessage context)
        {
            _started.Enqueue(context.Text);
            if (context.Text.StartsWith("throw", StringComparison.Ordinal))
                throw new InvalidOperationException(context.Text);
            if (context.Text.StartsWith("slow", StringComparison.Ordinal))
                await Release.Task;
        }
    }
}
