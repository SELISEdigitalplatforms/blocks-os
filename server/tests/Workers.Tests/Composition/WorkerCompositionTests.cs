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
        // On RabbitMQ every consumed subscription runs in parallel; each part's lane keeps its own queues serial.
        if (expected.RabbitMqConfiguration is { } rabbit)
            rabbit.ConsumerSubscriptions = [.. rabbit.ConsumerSubscriptions.Select(s => s.IsDeclareOnly ? s : PartLaneTests.Parallel(s))];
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

    /// <summary>
    /// Each part, composed alone the way the merged host composes it, against the merged container: per service type the
    /// part resolves, the merged container must resolve the same thing (implementation type, and for registrations
    /// rewritten to an area view, the area; factories by their registration site). A part that registers with TryAdd
    /// after another part would otherwise silently get the other part's implementation or view. Allowed: what
    /// <see cref="WorkerComposition.SharedServiceOwners"/> gives to the owning part.
    /// </summary>
    [Fact]
    public void No_service_has_two_implementations_across_parts()
    {
        var merged = new ServiceCollection();
        var mergedRegistrations = Compose(merged, WorkerComposition.Parts);
        var mergedRewrites = Rewrites(mergedRegistrations);
        var mergedEffective = Effective(merged);

        var problems = new List<string>();
        foreach (var part in WorkerComposition.Parts)
        {
            var alone = new ServiceCollection();
            var aloneRewrites = Rewrites(Compose(alone, [part]));
            foreach (var (serviceType, descriptor) in Effective(alone))
            {
                if (IsIntendedEnumerable(serviceType) || IsComposedPerHost(serviceType))
                    continue;

                var expected = Identity(descriptor, aloneRewrites);
                var actual = mergedEffective.TryGetValue(serviceType, out var mergedDescriptor) ? Identity(mergedDescriptor, mergedRewrites) : "nothing";
                if (expected == actual || IsOwnersRegistration(mergedDescriptor, mergedRewrites) || Equivalent.Contains((serviceType, expected, actual)))
                    continue;

                problems.Add($"{part.Module} {serviceType}: alone {expected}, merged {actual}");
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
        if (broker == "azure")
        {
            // Service Bus binds only what a part consumes: the function action queue is the blocks-functions service's.
            union.Remove("blocks_logic_action_function_listener");
            merged.Should().NotContain("blocks_logic_action_function_listener");
        }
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
    public void Localization_assistant_gets_the_model_resolver_reading_its_area_view()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(SeedAreas(
            ("Localization", "Ai:Provider", "BlocksAgents"), ("Localization", "Ai:DefaultModelId", "area-model"),
            ("Data", "Ai:DefaultModelId", "other-model")));

        var assistant = Resolve<IAssistantService>(built);

        var resolver = FieldValue(assistant, "_modelResolver");
        resolver.Should().BeOfType<TranslationModelResolver>();
        FieldValue(assistant, "_usesBlocksAgents").Should().Be(true);
        var configuration = (Microsoft.Extensions.Configuration.IConfiguration)FieldValue(resolver, "_configuration")!;
        LocalizationAiSettings.Read(configuration).DefaultModelId.Should().Be("area-model");
    }

    [Fact]
    public void Data_regex_assistant_reads_its_area_value()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(SeedAreas(
            ("Data", "ChatGptTemperature", "0.3"), ("Localization", "ChatGptTemperature", "0.9")));

        var assistant = Resolve<IRegexAssistantService>(built);

        Field(assistant, "_chatGptTemperature").Should().Be("0.3");
    }

    /// <summary>
    /// Story #373 Phase 2 H19: the Worker's <c>SendMailService</c> (queue consumer, workflow node) gets the mailbox
    /// attempt recorder; the parameter is optional, so a missing registration would silently record nothing.
    /// </summary>
    [Fact]
    public void Logic_send_service_records_every_attempt()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(SeedAreas());

        // The real attachment and password lookups need the storage part's concrete services; they are not under test.
        var send = Resolve<Mail.DomainService.Mails.ISendMailService>(built, services => services.AddSingleton(sp =>
            new Mail.DomainService.Mails.MailSendResolvers(
                Mock.Of<Mail.DomainService.Mails.IMailAttachmentResolver>(),
                Mock.Of<Mail.DomainService.Mails.IMailPasswordResolver>(),
                sp.GetRequiredService<Mail.DomainService.Mails.Recording.IMailAttemptRecorder>())));

        var service = send.Should().BeOfType<Mail.DomainService.Mails.SendMailService>().Subject;
        service.AttemptRecorder.Should().BeOfType<Mail.DomainService.Mails.Recording.MailAttemptRecorder>();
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
    public void Logic_secret_resolver_is_in_process_when_no_http_address_is_set()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(SeedAreas(("Os", "Functions:BlocksOsBaseUrl", "https://os.example")));

        Resolve<ISecretResolver>(built).Should().BeOfType<NugetSecretResolver>();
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
        // Story #258: every part adds its transfer areas, previews and job handlers to these lists.
        || serviceType == typeof(Blocks.DataTransfer.Areas.TransferArea)
        || serviceType == typeof(Blocks.DataTransfer.Areas.ITransferImportPreviewer)
        || serviceType == typeof(Blocks.DataTransfer.Jobs.ITransferExportHandler)
        || serviceType == typeof(Blocks.DataTransfer.Jobs.ITransferImportHandler)
        // Environment migration: each part adds its own steps and secret readers to these lists.
        || serviceType == typeof(Blocks.DataTransfer.Migration.ITransferMigrationStep)
        || serviceType == typeof(Blocks.DataTransfer.Migration.ITransferSecretReader)
        || (serviceType.IsGenericType && serviceType.GetGenericTypeDefinition() == typeof(IConsumer<>));

    /// <summary>Every part composed into a fresh collection (registrations only; nothing is resolved).</summary>
    private static IReadOnlyList<PartRegistrations> Compose(IServiceCollection services) => Compose(services, WorkerComposition.Parts);

    private static IReadOnlyList<PartRegistrations> Compose(IServiceCollection services, IReadOnlyList<IWorkerPart> parts)
    {
        var root = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var secret = new BlocksSecret
        {
            MessageConnectionString = Rabbit,
            DatabaseConnectionString = "mongodb://localhost:27017",
            CacheConnectionString = "127.0.0.1:6399,abortConnect=false",
        };
        return WorkerComposition.AddServices(services, parts, new AreaConfiguration(root), secret).Parts;
    }

    /// <summary>The factory descriptors AddWithAreaView put in, each to its implementation type and the part that registered it.</summary>
    private static Dictionary<ServiceDescriptor, (Type Implementation, IWorkerPart Part)> Rewrites(IReadOnlyList<PartRegistrations> registrations) =>
        registrations
            .SelectMany(r => r.RewrittenWithView.Select(pair => (Replacement: pair.Value, Implementation: pair.Key.ImplementationType!, r.Part)))
            .ToDictionary(x => x.Replacement, x => (x.Implementation, x.Part), (IEqualityComparer<ServiceDescriptor>)ReferenceEqualityComparer.Instance);

    /// <summary>What the container resolves per (non-keyed) service type: the last registration.</summary>
    private static Dictionary<Type, ServiceDescriptor> Effective(IServiceCollection services) =>
        services.Where(d => !d.IsKeyedService).GroupBy(d => d.ServiceType).ToDictionary(g => g.Key, g => g.Last());

    private static string Identity(ServiceDescriptor descriptor, Dictionary<ServiceDescriptor, (Type Implementation, IWorkerPart Part)> rewrites) =>
        rewrites.TryGetValue(descriptor, out var rewrite) ? $"{rewrite.Implementation.FullName} with the {rewrite.Part.Area} view"
        : descriptor.ImplementationType is { } type ? type.FullName!
        : descriptor.ImplementationInstance is { } instance ? $"an instance of {instance.GetType().FullName}"
        : $"the factory {descriptor.ImplementationFactory!.Method.DeclaringType?.FullName}.{descriptor.ImplementationFactory.Method.Name}";

    private static bool IsOwnersRegistration(ServiceDescriptor? descriptor, Dictionary<ServiceDescriptor, (Type Implementation, IWorkerPart Part)> rewrites) =>
        descriptor is not null
        && rewrites.TryGetValue(descriptor, out var rewrite)
        && WorkerComposition.SharedServiceOwners.TryGetValue(rewrite.Implementation.Assembly.GetName().Name!, out var owner)
        && rewrite.Part.Module == owner;

    /// <summary>
    /// Different implementation types that do the same thing, so the part resolving the other one is fine:
    /// monitor's <c>BlocksContextPrincipalAccessor</c> is a line-for-line copy of Blocks.DataAccess's, and
    /// <c>AddMonitorDataAccess</c> skips its own when another part has registered the data-access resolver (by design).
    /// </summary>
    private static readonly HashSet<(Type, string, string)> Equivalent =
    [
        (typeof(Blocks.Genesis.DataAccess.IAccessPrincipalAccessor),
            "Monitor.DomainService.Shared.DataAccess.BlocksContextPrincipalAccessor", "Blocks.DataAccess.BlocksContextPrincipalAccessor"),
    ];

    /// <summary>Registered by the composition per host, not by a part: they differ with the selected parts by design.</summary>
    private static bool IsComposedPerHost(Type serviceType) =>
        serviceType == typeof(ISourceQueue)
        || serviceType == typeof(PartLanes)
        || (serviceType.IsGenericType && serviceType.GetGenericTypeDefinition() == typeof(QueueRoutes<>));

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
    private static T Resolve<T>(BuiltWorkerHost built, Action<IServiceCollection>? replace = null) where T : class
    {
        var services = new ServiceCollection();
        foreach (var descriptor in built.Services.Where(d => d.ServiceType != typeof(IHostedService)))
        {
            ((ICollection<ServiceDescriptor>)services).Add(descriptor);
        }

        replace?.Invoke(services);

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
