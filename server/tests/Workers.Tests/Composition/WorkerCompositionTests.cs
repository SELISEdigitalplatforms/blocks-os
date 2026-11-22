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

namespace Workers.Tests.Composition;

/// <summary>
/// The two composed hosts (design §1, §2, §4, §5): <c>Worker</c> runs the parts named in <c>Worker:Modules</c> (all when
/// unset), each with its area's configuration view; <c>Lmt.Worker</c> runs both LMT parts. Until the routers (Task 5),
/// the composed host registers no <c>IConsumer</c> for the two shared message types.
/// </summary>
public class WorkerCompositionTests
{
    private const string Rabbit = WorkerHostFactory.RabbitConnection;

    public static TheoryData<string> Modules => new(WorkerComposition.Modules);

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
    public void The_shared_message_types_have_no_consumer_until_the_routers()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>();

        var routes = new RoutingTable(built.Services).Routes;
        routes.Should().NotContainKey(nameof(BlocksAction));
        routes.Should().NotContainKey("PublishScheduleCommand");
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
