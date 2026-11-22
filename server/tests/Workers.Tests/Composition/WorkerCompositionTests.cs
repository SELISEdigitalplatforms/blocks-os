using System.Reflection;
using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Workers;
using DataGateway.DomainService.Services.RegexAssistant;
using FluentAssertions;
using Functions.DomainService.Services;
using Localization.DomainService.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monitor.Worker;
using Moq;
using MongoDB.Bson;
using MongoDB.Driver;
using Worker;
using Worker.Routing;
using Microsoft.Extensions.Configuration;

namespace Workers.Tests.Composition;

/// <summary>
/// The two composed hosts (design §1, §2, §4, §5): <c>Worker</c> runs the parts named in <c>Worker:Modules</c> (all when
/// unset), each with its area's configuration view; <c>Lmt.Worker</c> runs both LMT parts. Every consumed message type
/// goes through one <see cref="QueueRouter{T}"/> (Task 5).
/// </summary>
public class WorkerCompositionTests
{
    private const string Rabbit = WorkerHostFactory.RabbitConnection;

    public static TheoryData<string> Modules => new(WorkerComposition.Modules);

    public static TheoryData<Type> HeavyEvents => new(HeavyConsumerCapTests.EventByKind.Values);

    [Fact]
    public void Service_names_are_the_new_ones()
    {
        global::Worker.Program.ServiceName.Should().Be("blocks-os-net-react-worker");
        global::Lmt.Worker.Program.ServiceName.Should().Be("blocks-os-net-react-lmt-worker");
    }

    [Fact]
    public void Modules_are_the_seven_parts_with_logic_last()
    {
        WorkerComposition.Modules.Should().Equal("os", "data", "localization", "scheduler", "mailboxsync", "monitor", "logic");
        WorkerComposition.Parts.Select(p => p.Module).Should().Equal(WorkerComposition.Modules);
    }

    [Fact]
    public void Monitor_only_binds_only_monitor_queues()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Rabbit, modules: "monitor");

        var expected = new MonitorWorkerPart().CreateMessageConfiguration(built.Secret).RabbitMqConfiguration!
            .ConsumerSubscriptions.Select(s => s.QueueName);
        built.MessageConfiguration.RabbitMqConfiguration!.ConsumerSubscriptions.Select(s => s.QueueName)
            .Should().Equal(expected);
        built.MessageConfiguration.RabbitMqConfiguration.ConsumerSubscriptions.Select(s => s.QueueName)
            .Should().NotContain(q => q.StartsWith("blocks_logic", StringComparison.Ordinal) || q == "blocks_project_listener");
        built.HostedServiceTypes.Should().Contain(typeof(MonitorLeaderService));
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void Each_module_builds_alone(string module)
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Rabbit, modules: module);

        var part = WorkerComposition.Parts.Single(p => p.Module == module);
        var expected = MessageConfigurationMerger.Merge([(part.CreateMessageConfiguration(built.Secret), part.DeclareOnlyQueues)], 0);
        built.MessageConfiguration.Should().BeEquivalentTo(expected);
        var routes = () => new RoutingTable(built.Services);
        routes.Should().NotThrow(module);
    }

    [Theory]
    [InlineData("rabbit")]
    [InlineData("azure")]
    public void All_modules_bind_the_merge_of_the_seven_parts(string broker)
    {
        var connection = broker == "rabbit" ? Rabbit : "Endpoint=sb://ns.servicebus.windows.net/;SharedAccessKey=y";
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: connection);

        var parts = WorkerComposition.Parts;
        var expected = MessageConfigurationMerger.Merge(
            [.. parts.Select(p => (p.CreateMessageConfiguration(built.Secret), p.DeclareOnlyQueues))],
            parts.Count - 1);
        built.MessageConfiguration.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public void The_queues_the_old_hosts_drained_are_consumed_not_declared_only()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Rabbit);

        var subscriptions = built.MessageConfiguration.RabbitMqConfiguration!.ConsumerSubscriptions.ToDictionary(s => s.QueueName);
        foreach (var queue in new[] { "blocks_data_cleanup_listener", "blocks_generic_migration_listener", "blocks_migration_topic1" })
        {
            subscriptions[queue].IsDeclareOnly.Should().BeFalse(queue);
        }

        // Only declared by localization, consumed by os.
        subscriptions["blocks_migration_topic"].IsDeclareOnly.Should().BeFalse();
    }

    [Fact]
    public void Blank_modules_run_every_part()
    {
        using var all = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Rabbit);
        using var blank = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Rabbit, modules: " ");

        blank.MessageConfiguration.Should().BeEquivalentTo(all.MessageConfiguration);
        blank.HostedServiceTypes.Should().BeEquivalentTo(all.HostedServiceTypes);
    }

    [Fact]
    public void Unknown_module_fails_startup()
    {
        var act = () => WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "logic,lmt");

        act.Should().Throw<InvalidOperationException>().WithMessage("*lmt*");
    }

    [Fact]
    public void Routing_table_builds_for_all_modules_and_for_each_module()
    {
        string?[] selections = [null, .. WorkerComposition.Modules];
        foreach (var modules in selections)
        {
            using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: modules);
            var routes = () => new RoutingTable(built.Services);
            routes.Should().NotThrow(modules ?? "all modules");
        }
    }

    [Fact]
    public void Full_host_builds_with_every_module()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>();

        var routes = new RoutingTable(built.Services).Routes;

        routes.Should().ContainKeys(nameof(BlocksAction), "PublishScheduleCommand", "MigrationCompletionEvent", "EnvironmentDataMigrationEvent");
        routes.Values.Should().OnlyContain(r => r.ConsumerType.IsGenericType && r.ConsumerType.GetGenericTypeDefinition() == typeof(IConsumer<>));
    }

    [Theory]
    [InlineData("rabbit")]
    [InlineData("azure")]
    public void No_message_type_has_two_consumers(string broker)
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Connection(broker));

        // Every IConsumer<T> registration (type, factory or instance), grouped by the name Genesis routes by.
        var consumers = built.Services
            .Where(d => !d.IsKeyedService && d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IConsumer<>))
            .GroupBy(d => d.ServiceType.GetGenericArguments()[0].Name)
            .ToList();
        consumers.Should().OnlyContain(g => g.Count() == 1, string.Join(", ", consumers.Where(g => g.Count() > 1).Select(g => g.Key)));
        new RoutingTable(built.Services).Routes.Keys.Should().BeEquivalentTo(consumers.Select(g => g.Key));
    }

    [Fact]
    public void No_service_has_two_implementations_across_parts()
    {
        var services = new ServiceCollection();
        var registrations = Compose(services);
        var kept = new HashSet<ServiceDescriptor>(services, ReferenceEqualityComparer.Instance);

        var problems = new List<string>();
        // What each part resolves when alone: its last type registration per service type.
        var effective = registrations
            .SelectMany(r => r.Registered
                .Where(d => !d.IsKeyedService && d.ImplementationType is not null && !IsIntendedEnumerable(d.ServiceType))
                .GroupBy(d => d.ServiceType)
                .Select(g => (r.Part, ServiceType: g.Key, Implementation: g.Last().ImplementationType!)))
            .GroupBy(x => x.ServiceType);
        foreach (var service in effective)
        {
            if (service.Select(x => x.Implementation).Distinct().Count() > 1)
            {
                problems.Add($"{service.Key}: {string.Join(", ", service.Select(x => $"{x.Part.Module} {x.Implementation.Name}"))}");
            }
        }

        // The same implementation registered by parts of different areas, each rewritten to read its own view: the last
        // one would win for every part, unless the composition kept only the owner's.
        var rewritten = registrations
            .SelectMany(r => r.RewrittenWithView.Select(pair => (r.Part, Registered: pair.Key, Replacement: pair.Value)))
            .GroupBy(x => x.Registered.ServiceType);
        foreach (var service in rewritten)
        {
            var areas = service.Where(x => kept.Contains(x.Replacement)).Select(x => (x.Part.Module, x.Part.Area)).Distinct().ToList();
            if (areas.Select(a => a.Area).Distinct().Count() > 1)
            {
                problems.Add($"{service.Key}: area views of {string.Join(", ", areas.Select(a => $"{a.Module} ({a.Area})"))}");
            }
        }

        problems.Should().BeEmpty(string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Identifier_services_registered_by_os_and_logic_read_os_view()
    {
        var services = new ServiceCollection();
        var registrations = Compose(services);
        var kept = new HashSet<ServiceDescriptor>(services, ReferenceEqualityComparer.Instance);

        var identifier = registrations
            .SelectMany(r => r.RewrittenWithView.Select(pair => (r.Part.Module, Registered: pair.Key, Replacement: pair.Value)))
            .Where(x => x.Registered.ImplementationType!.Assembly.GetName().Name == "Identifier.DomainService")
            .ToList();
        identifier.Select(x => x.Module).Distinct().Should().BeEquivalentTo(["os", "logic"]);
        identifier.Where(x => kept.Contains(x.Replacement)).Select(x => x.Module).Distinct().Should().Equal("os");
    }

    [Theory]
    [InlineData("rabbit")]
    [InlineData("azure")]
    public void Every_old_subscription_is_bound_once(string broker)
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Connection(broker));

        var union = WorkerComposition.Parts.SelectMany(p => QueueNames(p.CreateMessageConfiguration(built.Secret))).Distinct().ToList();
        var merged = QueueNames(built.MessageConfiguration);

        merged.Should().OnlyHaveUniqueItems();
        merged.Should().BeEquivalentTo(union);
    }

    [Fact]
    public void Mailboxsync_alone_on_service_bus_binds_no_logic_queue()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Connection("azure"), modules: "mailboxsync");

        var bus = built.MessageConfiguration.AzureServiceBusConfiguration!;
        bus.Queues.Should().BeEmpty("mailboxsync only declares logic's queues; logic consumes them");
        bus.Topics.Should().BeEmpty();
    }

    [Fact]
    public void Localization_alone_on_service_bus_has_no_migration_topic_subscription()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Connection("azure"), modules: "localization");

        built.MessageConfiguration.AzureServiceBusConfiguration!.Topics.Should().NotContain("blocks_migration_topic");
    }

    [Theory]
    [MemberData(nameof(HeavyEvents))]
    public void Heavy_events_go_through_the_router_to_their_gate(Type eventType)
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>();

        var consumer = built.Services.Single(d => d.ServiceType == typeof(IConsumer<>).MakeGenericType(eventType));
        consumer.ImplementationType.Should().Be(typeof(QueueRouter<>).MakeGenericType(eventType));
        var routes = RoutesOf(built, eventType);
        routes.Should().NotBeEmpty();
        routes.Values.Should().OnlyContain(r => r.Handler.IsGenericType && r.Handler.GetGenericTypeDefinition() == typeof(GatedConsumer<,>)
            && r.Handler.GetGenericArguments()[0] == eventType);
    }

    [Fact]
    public void Localization_part_reads_its_area_value()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(SeedAreas(
            ("Localization", "ChatGptTemperature", "0.7"), ("Data", "ChatGptTemperature", "0.1")));

        var assistant = Resolve<IAssistantService>(built);

        Field(assistant, "_chatGptTemperature").Should().Be("0.7");
    }

    [Fact]
    public void Data_regex_assistant_reads_its_area_value()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(SeedAreas(
            ("Data", "ChatGptTemperature", "0.3"), ("Localization", "ChatGptTemperature", "0.9")));

        var assistant = Resolve<IRegexAssistantService>(built);

        Field(assistant, "_chatGptTemperature").Should().Be("0.3");
    }

    [Fact]
    public void Logic_secret_resolver_reads_its_area_value()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(SeedAreas(
            ("Logic", "Functions:BlocksOsBaseUrl", "https://logic.example"), ("Os", "Functions:BlocksOsBaseUrl", "https://os.example")));

        var resolver = Resolve<ISecretResolver>(built);

        resolver.Should().BeOfType<BlocksOsHttpSecretResolver>();
        var configuration = (Microsoft.Extensions.Configuration.IConfiguration)FieldValue(resolver, "_configuration")!;
        configuration["Functions:BlocksOsBaseUrl"].Should().Be("https://logic.example");
    }

    [Fact]
    public void Lmt_worker_builds_with_both_parts()
    {
        using var built = WorkerHostFactory.BuildFor<global::Lmt.Worker.Program>(messageConnectionString: Rabbit);

        built.HostedServiceTypes.Should().Contain(typeof(global::Lmt.ManagedService.Worker.LmtWorker));
        new RoutingTable(built.Services).Routes.Keys.Should().BeEquivalentTo(
            ["PublishScheduleCommand", "RunBackupCommand", "RunCleanupCommand", "RunHydrationCheckCommand", "ArchiveRestoreMessage", "ColdRestoreMessage"]);
        built.MessageConfiguration.RabbitMqConfiguration!.ConsumerSubscriptions.Select(s => s.QueueName).Should().BeEquivalentTo(
            "log_trace_backup_queue", "blocks-cold-restore-queue", "blocks-archive-restore-queue", "lmt-cleanup-queue", "lmt-hydration-check-queue");
    }

    /// <summary>The routes the host registered for <paramref name="messageType"/> (its <c>QueueRoutes&lt;T&gt;</c> singleton).</summary>
    internal static IReadOnlyDictionary<string, QueueRoute> RoutesOf(BuiltWorkerHost built, Type messageType)
    {
        var instance = built.Services.Single(d => d.ServiceType == typeof(QueueRoutes<>).MakeGenericType(messageType)).ImplementationInstance!;
        return (IReadOnlyDictionary<string, QueueRoute>)instance.GetType().GetProperty(nameof(QueueRoutes<object>.Routes))!.GetValue(instance)!;
    }

    private static string Connection(string broker) =>
        broker == "rabbit" ? Rabbit : "Endpoint=sb://ns.servicebus.windows.net/;SharedAccessKey=y";

    private static List<string> QueueNames(MessageConfiguration configuration) =>
    [
        .. configuration.RabbitMqConfiguration?.ConsumerSubscriptions.Select(s => s.QueueName) ?? [],
        .. configuration.AzureServiceBusConfiguration?.Queues ?? [],
        .. configuration.AzureServiceBusConfiguration?.Topics ?? [],
    ];

    /// <summary>Services several parts add implementations of on purpose: each one is used.</summary>
    private static bool IsIntendedEnumerable(Type serviceType) =>
        serviceType == typeof(IHostedService)
        || serviceType == typeof(Mail.DomainService.Mails.Strategies.IInboundMailPoller)
        || (serviceType.IsGenericType && serviceType.GetGenericTypeDefinition() == typeof(IConsumer<>));

    /// <summary>Every part composed into a fresh collection (registrations only; nothing is resolved).</summary>
    private static IReadOnlyList<PartRegistrations> Compose(IServiceCollection services)
    {
        var root = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var secret = new BlocksSecret
        {
            MessageConnectionString = Rabbit,
            DatabaseConnectionString = "mongodb://localhost:27017",
            CacheConnectionString = "127.0.0.1:6399,abortConnect=false",
        };
        return WorkerComposition.AddServices(services, WorkerComposition.Parts, new AreaConfiguration(root), secret);
    }

    private static Action<IMongoDatabase> SeedAreas(params (string Area, string Key, string Value)[] values) => database =>
    {
        var areas = new BsonDocument();
        foreach (var (area, key, value) in values)
        {
            var section = areas.Contains(area) ? areas[area].AsBsonDocument : new BsonDocument();
            var segments = key.Split(':');
            var target = section;
            foreach (var segment in segments[..^1])
            {
                if (!target.Contains(segment))
                    target[segment] = new BsonDocument();
                target = target[segment].AsBsonDocument;
            }

            target[segments[^1]] = value;
            areas[area] = section;
        }

        database.GetCollection<BsonDocument>("KeyValueStores").InsertOne(new BsonDocument
        {
            { "Key", ServiceSecretDocument.Key },
            { "Value", new BsonDocument { { "PeriodicPingConfiguration", new BsonDocument { { "Enabled", "false" } } }, { "Areas", areas } } },
        });
    };

    private static string? Field(object target, string name) => (string?)FieldValue(target, name);

    private static object? FieldValue(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);

    /// <summary>
    /// Resolves from the host's own registrations; what Genesis <c>ConfigureWorker</c> would add (interfaces only) is
    /// faked on demand.
    /// </summary>
    private static T Resolve<T>(BuiltWorkerHost built) where T : class
    {
        var services = new ServiceCollection();
        foreach (var descriptor in built.Services.Where(d => d.ServiceType != typeof(IHostedService)))
        {
            ((ICollection<ServiceDescriptor>)services).Add(descriptor);
        }

        services.AddSingleton<IBlocksSecret>(built.Secret);
        services.AddSingleton(new System.Diagnostics.ActivitySource("Workers.Tests"));

        const string prefix = "Unable to resolve service for type '";
        var faked = new List<Type>();
        for (var attempt = 0; attempt < 80; attempt++)
        {
            var provider = services.BuildServiceProvider();
            try
            {
                return provider.GetRequiredService<T>();
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith(prefix, StringComparison.Ordinal))
            {
                var name = ex.Message[prefix.Length..];
                name = name[..name.IndexOf('\'', StringComparison.Ordinal)];
                var missing = AppDomain.CurrentDomain.GetAssemblies().SelectMany(Types).FirstOrDefault(t => t.ToString() == name);
                if (missing is null || !missing.IsInterface || faked.Contains(missing))
                    throw;

                faked.Add(missing);
                var mock = (Mock)Activator.CreateInstance(typeof(Mock<>).MakeGenericType(missing))!;
                mock.DefaultValue = DefaultValue.Mock;
                services.AddSingleton(missing, mock.Object);
            }
        }

        throw new InvalidOperationException("Too many missing services faked: " + string.Join(", ", faked));
    }

    private static IEnumerable<Type> Types(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.OfType<Type>();
        }
    }
}
