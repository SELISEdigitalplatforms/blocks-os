using Blocks.Genesis;
using Blocks.Hosting.Workers;
using FluentAssertions;
using Localization.Worker.Consumers;
using Logic.Worker.Consumers.Actions;
using Logic.Worker.Consumers.Workflow;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Identifier.DomainService.Dtos;
using Os.Worker.Consumers.Migration;
using Os.Worker.Consumers.Webhooks;
using Worker;
using Worker.Routing;
using LocalizationMigrationEvent = Localization.DomainService.Shared.Events.EnvironmentDataMigrationEvent;

namespace Workers.Tests.Composition;

/// <summary>
/// The merged worker routes every message type by the queue it came from (design §3, Task 5 addendum A): one
/// <see cref="QueueRouter{T}"/> per type, each queue to the handler of the part that binds it, anything else logged
/// and dropped.
/// </summary>
public class RouterTests
{
    public static TheoryData<string, string, Type> ActionQueues => new()
    {
        { "blocks_logic_action_workflow_listener", "logic", typeof(BlocksActionConsumer) },
        { "blocks_logic_action_function_listener", "logic", typeof(BlocksActionConsumer) },
        { "blocks_os_action_webhook_listener", "os", typeof(WebhookActionConsumer) },
    };

    public static TheoryData<string, string, Type> ScheduleQueues => new()
    {
        { "blocks_logic_workflow_scheduler_trigger_listener", "logic", typeof(SchedulerTriggerConsumer) },
        { "eurolm_maintenance_listener", "localization", typeof(UilmMaintenanceConsumer) },
    };

    [Theory]
    [MemberData(nameof(ActionQueues))]
    public void Action_goes_to_the_handler_of_its_queue(string queue, string module, Type handler)
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>();

        var routes = Routes<BlocksAction>(built);

        // Each part owns every queue it binds, as its old worker did: the other queues of a part go to the same handler.
        routes.Routes.Values.Select(r => r.Module).Distinct().Should().BeEquivalentTo(["logic", "os"]);
        (routes.Routes[queue].Module, routes.Routes[queue].Handler).Should().Be((module, handler));
    }

    [Theory]
    [MemberData(nameof(ScheduleQueues))]
    public void Schedule_goes_to_the_handler_of_its_queue(string queue, string module, Type handler)
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>();

        // Logic's and localization's PublishScheduleCommand are two CLR types of one name: the router takes the wire type.
        var routes = Routes<Worker.Routing.Wire.PublishScheduleCommand>(built);

        routes.Routes.Values.Select(r => r.Module).Distinct().Should().BeEquivalentTo(["logic", "localization"]);
        (routes.Routes[queue].Module, routes.Routes[queue].Handler).Should().Be((module, handler));
    }

    [Fact]
    public void Queue_names_match_whatever_their_case()
    {
        var routes = new QueueRoutes<TestMessage>([new("Queue_A", new QueueRoute("a", typeof(HandlerA), typeof(TestMessage)))]);

        routes.Routes.Should().ContainKey("queue_a");
    }

    [Fact]
    public void Localizations_migration_event_on_the_os_generic_migration_queue_is_dropped()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>();

        var routes = Routes<LocalizationMigrationEvent>(built);

        routes.Routes.Should().NotContainKey("blocks_generic_migration_listener");
        routes.Routes["blocks_localization_environment_data_migration_listener"].Module.Should().Be("localization");
    }

    [Fact]
    public void Migration_completion_reaches_os_from_its_topic_and_is_dropped_from_logics()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>();

        var routes = Routes<MigrationCompletionEvent>(built);

        routes.Routes.Should().NotContainKey("blocks_migration_topic1");
        (routes.Routes["blocks_migration_topic"].Module, routes.Routes["blocks_migration_topic"].Handler)
            .Should().Be(("os", typeof(MigrationCompletionConsumer)));
    }

    [Fact]
    public void Service_bus_topics_route_by_topic_name()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(
            messageConnectionString: "Endpoint=sb://ns.servicebus.windows.net/;SharedAccessKey=y");

        var completion = Routes<MigrationCompletionEvent>(built).Routes;
        completion["blocks_migration_topic"].Module.Should().Be("os");
        completion.Should().NotContainKey("blocks_migration_topic1");
        var actions = Routes<BlocksAction>(built).Routes;
        actions["blocks_logic_action_workflow_listener"].Handler.Should().Be(typeof(BlocksActionConsumer));
        actions["blocks_logic_action_function_listener"].Handler.Should().Be(typeof(BlocksActionConsumer));
        actions["blocks_os_action_webhook_listener"].Handler.Should().Be(typeof(WebhookActionConsumer));
    }

    [Fact]
    public async Task Message_goes_to_the_handler_of_its_queue()
    {
        var (router, source, logger, provider) = Router();
        await using var _ = provider;

        source.Current = "QUEUE_B";
        await router.Consume(new TestMessage("one"));

        provider.GetRequiredService<HandlerA>().Received.Should().BeEmpty();
        provider.GetRequiredService<HandlerB>().Received.Should().Equal("one");
        logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Unknown_queue_is_logged_and_dropped()
    {
        var (router, source, logger, provider) = Router();
        await using var _ = provider;

        source.Current = "queue_c";
        await router.Consume(new TestMessage("one"));

        provider.GetRequiredService<HandlerA>().Received.Should().BeEmpty();
        provider.GetRequiredService<HandlerB>().Received.Should().BeEmpty();
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning
            && e.Message.Contains("queue_c", StringComparison.Ordinal) && e.Message.Contains(nameof(TestMessage), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Message_without_a_source_queue_is_logged_and_dropped()
    {
        var (router, _, logger, provider) = Router();
        await using var __ = provider;

        await router.Consume(new TestMessage("one"));

        provider.GetRequiredService<HandlerA>().Received.Should().BeEmpty();
        // After Task 5c every message carries its queue: none means the adapter is broken.
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Message.Contains(nameof(TestMessage), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unregistered_handler_is_logged_and_dropped()
    {
        var source = new FakeSourceQueue { Current = "queue_a" };
        var logger = new RecordingLogger<QueueRouter<TestMessage>>();
        await using var provider = new ServiceCollection().BuildServiceProvider();
        var router = new QueueRouter<TestMessage>(
            provider, source, logger, new QueueRoutes<TestMessage>([new("queue_a", new QueueRoute("a", typeof(HandlerA), typeof(TestMessage)))]));

        await router.Invoking(r => r.Consume(new TestMessage("one"))).Should().NotThrowAsync();

        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains("queue_a", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Handler_of_a_disabled_module_is_logged_and_dropped()
    {
        // Two consuming parts, so the host routes; logic is not one of them.
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "os,monitor");
        var source = new FakeSourceQueue { Current = "blocks_logic_action_workflow_listener" };
        var logger = new RecordingLogger<QueueRouter<BlocksAction>>();
        var router = new QueueRouter<BlocksAction>(built.Host.Services, source, logger, Routes<BlocksAction>(built));

        await router.Invoking(r => r.Consume(new BlocksAction { Id = "evt-1", Action = "iam.user.created" })).Should().NotThrowAsync();

        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning
            && e.Message.Contains("blocks_logic_action_workflow_listener", StringComparison.Ordinal)
            && e.Message.Contains(nameof(BlocksAction), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Wire_message_is_read_into_each_handlers_own_type()
    {
        var logic = new LogicScheduleHandler();
        var localization = new LocalizationScheduleHandler();
        await using var provider = new ServiceCollection().AddSingleton(logic).AddSingleton(localization).BuildServiceProvider();
        var source = new FakeSourceQueue();
        var router = new QueueRouter<Worker.Routing.Wire.PublishScheduleCommand>(provider, source, new RecordingLogger<QueueRouter<Worker.Routing.Wire.PublishScheduleCommand>>(),
            new QueueRoutes<Worker.Routing.Wire.PublishScheduleCommand>(
            [
                new("logic_queue", new QueueRoute("logic", typeof(LogicScheduleHandler), typeof(Scheduler.DomainService.Models.PublishScheduleCommand))),
                new("maintenance_queue", new QueueRoute("localization", typeof(LocalizationScheduleHandler), typeof(Localization.DomainService.Services.UilmStorage.PublishScheduleCommand))),
            ]));
        // As the scheduler sends it, read the way Genesis's Consumer reads a body into the route's type.
        var body = System.Text.Json.JsonSerializer.Serialize(new Scheduler.DomainService.Models.PublishScheduleCommand { ItemId = "sch-1", Payload = """{"task":"uilm-maintenance"}""" });
        var wire = System.Text.Json.JsonSerializer.Deserialize<Worker.Routing.Wire.PublishScheduleCommand>(body)!;

        source.Current = "logic_queue";
        await router.Consume(wire);
        source.Current = "maintenance_queue";
        await router.Consume(wire);

        logic.Received.Should().ContainSingle().Which.Should().BeEquivalentTo(new { ItemId = "sch-1", Payload = """{"task":"uilm-maintenance"}""" });
        localization.Received.Should().ContainSingle().Which.Payload.Should().Be("""{"task":"uilm-maintenance"}""");
    }

    [Fact]
    public void Every_consumed_type_is_routed_and_its_router_is_its_only_consumer()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>();

        var consumers = built.Services.Where(d => d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IConsumer<>)).ToList();
        consumers.Should().NotBeEmpty();
        consumers.Should().OnlyContain(d => d.ImplementationType != null
            && d.ImplementationType.IsGenericType && d.ImplementationType.GetGenericTypeDefinition() == typeof(QueueRouter<>));
        foreach (var consumer in consumers)
        {
            var routesType = typeof(QueueRoutes<>).MakeGenericType(consumer.ServiceType.GetGenericArguments()[0]);
            built.Services.Should().ContainSingle(d => d.ServiceType == routesType, consumer.ServiceType.ToString());
        }
    }

    [Fact]
    public async Task Host_does_not_start_without_the_source_queue()
    {
        // The Genesis services ConfigureWorker would register (the hosted services are built before any starts) are
        // recursive mocks, added as the start asks for them; a recording worker stands in for its message workers.
        var genesis = new List<Type>();
        for (var attempt = 0; ; attempt++)
        {
            var genesisWorker = new RecordingWorker();
            using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "scheduler,monitor", genesisWorkers: services =>
            {
                foreach (var type in genesis)
                {
                    var mock = (Moq.Mock)Activator.CreateInstance(typeof(Moq.Mock<>).MakeGenericType(type))!;
                    mock.DefaultValue = Moq.DefaultValue.Mock;
                    services.AddSingleton(type, mock.Object);
                }

                services.AddSingleton<IHostedService>(genesisWorker);
            });

            built.Services.First(d => d.ServiceType == typeof(IHostedService)).ImplementationType.Should().Be(typeof(SourceQueueCheck),
                "the check starts before every other hosted service, Genesis's message workers included");
            built.Services.Single(d => d.ServiceType == typeof(ISourceQueue)).ImplementationType.Should().Be(typeof(UnavailableSourceQueue));

            var thrown = await built.Host.Invoking(h => h.StartAsync()).Should().ThrowAsync<InvalidOperationException>();
            const string missing = "Unable to resolve service for type '";
            var message = thrown.Which.Message;
            if (message.StartsWith(missing, StringComparison.Ordinal) && attempt < 20)
            {
                var name = message[missing.Length..message.IndexOf('\'', missing.Length)];
                var type = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == "Blocks.Genesis")
                    .SelectMany(a => a.GetTypes()).Single(t => t.FullName == name && t.IsInterface);
                genesis.Add(type);
                continue;
            }

            message.Should().Be("Worker needs SeliseBlocks.Genesis.OS with MessageContext.Queue (PR blocks-genesis-net#213); see Task 5c");
            genesisWorker.Started.Should().BeFalse("no message worker may take messages it cannot route");
            break;
        }

        await new SourceQueueCheck(new FakeSourceQueue()).Invoking(c => c.StartAsync(CancellationToken.None)).Should().NotThrowAsync();
    }

    /// <summary>Stands in for a Genesis message worker, which <c>ConfigureWorker</c> registers after the parts.</summary>
    private sealed class RecordingWorker : IHostedService
    {
        public bool Started { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            Started = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact]
    public void A_host_without_routers_needs_no_source_queue()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "mailboxsync");

        built.Services.Should().NotContain(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(SourceQueueCheck));
    }

    [Fact]
    public void All_modules_start_with_the_source_queue_check()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>();

        built.Services.First(d => d.ServiceType == typeof(IHostedService)).ImplementationType.Should().Be(typeof(SourceQueueCheck));
    }

    public static TheoryData<string> OneConsumingPart => new([.. WorkerComposition.Modules, "mailboxsync,monitor"]);

    /// <summary>
    /// At most one selected part has handlers (ruling R12): nothing needs routing by source queue, so the host registers
    /// the part's consumers as the old host did, with no router, lane or source queue check, and starts before Task 5c.
    /// </summary>
    [Theory]
    [MemberData(nameof(OneConsumingPart))]
    public void Host_with_one_consuming_part_routes_directly_and_needs_no_source_queue(string modules)
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: modules);

        built.Services.Should().NotContain(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(SourceQueueCheck));
        built.Services.Should().NotContain(d => d.ServiceType == typeof(ISourceQueue) || d.ServiceType == typeof(PartLanes));
        built.Services.Should().NotContain(d => d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(QueueRoutes<>));
        built.Services.Should().NotContain(d => d.ImplementationType != null && d.ImplementationType.IsGenericType
            && d.ImplementationType.GetGenericTypeDefinition() == typeof(QueueRouter<>));
        built.MessageConfiguration.RabbitMqConfiguration!.ConsumerSubscriptions.Where(s => s.ParallelProcessing)
            .Should().OnlyContain(s => s.PrefetchCount == 8, "only logic's node queues run in parallel, as in the old hosts");
        var routes = () => new RoutingTable(built.Services);
        routes.Should().NotThrow();
    }

    [Fact]
    public void Monitor_alone_takes_its_queue_straight_to_the_old_consumer()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "monitor");

        built.Services.Should().ContainSingle(d => d.ServiceType == typeof(IConsumer<global::Monitor.DomainService.Shared.Entity.MonitorConfigurationUpdateQueue>))
            .Which.ImplementationType.Should().Be(typeof(global::Monitor.Worker.Consumers.MonitorConfigurationUpdateConsumer));
        new RoutingTable(built.Services).Routes[nameof(global::Monitor.DomainService.Shared.Entity.MonitorConfigurationUpdateQueue)].ConsumerType
            .Should().Be(typeof(IConsumer<global::Monitor.DomainService.Shared.Entity.MonitorConfigurationUpdateQueue>));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void Part_alone_registers_its_consumers_as_it_does_itself(string module)
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: module);
        var part = WorkerComposition.Parts.Single(p => p.Module == module);
        var own = new ServiceCollection();
        part.AddServices(own, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), built.Secret);

        Consumers(built.Services).Should().BeEquivalentTo(Consumers(own), module);
    }

    public static TheoryData<string> Modules => new(WorkerComposition.Modules);

    /// <summary>Type registrations Genesis's RoutingTable reads: those whose implementation consumes a message type.</summary>
    private static List<(Type ServiceType, Type Implementation, ServiceLifetime Lifetime)> Consumers(IServiceCollection services) =>
    [
        .. services
            .Where(d => !d.IsKeyedService && d.ImplementationType is { } type && type.GetInterfaces()
                .Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IConsumer<>)))
            .Select(d => (d.ServiceType, d.ImplementationType!, d.Lifetime)),
    ];

    internal static QueueRoutes<T> Routes<T>(BuiltWorkerHost built) => built.Host.Services.GetRequiredService<QueueRoutes<T>>();

    private static (QueueRouter<TestMessage> Router, FakeSourceQueue Source, RecordingLogger<QueueRouter<TestMessage>> Logger, ServiceProvider Provider) Router()
    {
        var provider = new ServiceCollection().AddSingleton<HandlerA>().AddSingleton<HandlerB>().BuildServiceProvider();
        var source = new FakeSourceQueue();
        var logger = new RecordingLogger<QueueRouter<TestMessage>>();
        var routes = new QueueRoutes<TestMessage>(
        [
            new("queue_a", new QueueRoute("a", typeof(HandlerA), typeof(TestMessage))),
            new("queue_b", new QueueRoute("b", typeof(HandlerB), typeof(TestMessage))),
        ]);
        return (new QueueRouter<TestMessage>(provider, source, logger, routes), source, logger, provider);
    }

    public sealed record TestMessage(string Text);

    public sealed class LogicScheduleHandler : IConsumer<Scheduler.DomainService.Models.PublishScheduleCommand>
    {
        public List<Scheduler.DomainService.Models.PublishScheduleCommand> Received { get; } = [];

        public Task Consume(Scheduler.DomainService.Models.PublishScheduleCommand context)
        {
            Received.Add(context);
            return Task.CompletedTask;
        }
    }

    public sealed class LocalizationScheduleHandler : IConsumer<Localization.DomainService.Services.UilmStorage.PublishScheduleCommand>
    {
        public List<Localization.DomainService.Services.UilmStorage.PublishScheduleCommand> Received { get; } = [];

        public Task Consume(Localization.DomainService.Services.UilmStorage.PublishScheduleCommand context)
        {
            Received.Add(context);
            return Task.CompletedTask;
        }
    }

    public sealed class HandlerA : IConsumer<TestMessage>
    {
        public List<string> Received { get; } = [];

        public Task Consume(TestMessage context)
        {
            Received.Add(context.Text);
            return Task.CompletedTask;
        }
    }

    public sealed class HandlerB : IConsumer<TestMessage>
    {
        public List<string> Received { get; } = [];

        public Task Consume(TestMessage context)
        {
            Received.Add(context.Text);
            return Task.CompletedTask;
        }
    }
}

/// <summary>The source queue a test sets (Genesis's <c>MessageContext.Queue</c> is not released yet).</summary>
public sealed class FakeSourceQueue : ISourceQueue
{
    public string? Current { get; set; }
}
