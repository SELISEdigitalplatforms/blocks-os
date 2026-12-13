using System.Reflection;
using Blocks.Genesis;
using Blocks.Hosting.Background;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;

namespace Workers.Tests.LogicHost;

/// <summary>
/// Logic.Worker equals the old logic worker (import/blocks-logic/server/Worker at the cut-off): its 9 consumers, its
/// queues and topic verbatim with their prefetch and parallel settings (design §9.1), its hosted services, its Genesis
/// name.
/// </summary>
public class LogicConsumerTableTests
{
    /// <summary>Message type name and the consumer the old worker registered for it.</summary>
    public static readonly IReadOnlyDictionary<string, string> Consumers = new Dictionary<string, string>
    {
        ["SendMail"] = "Logic.Worker.Consumers.Mail.SendConsumer",
        ["AddExcuationNodeEvent"] = "Logic.Worker.Consumers.Workflow.AddExcuationNodeConsumer",
        ["WorkflowImportEvent"] = "Logic.Worker.Consumers.Workflow.WorkflowImportConsumer",
        ["DataChangeEvent"] = "Logic.Worker.Consumers.Workflow.DataTriggerConsumer",
        ["BlocksAction"] = "Logic.Worker.Consumers.Actions.BlocksActionConsumer",
        ["EmailTriggerEvent"] = "Logic.Worker.Consumers.Workflow.EmailTriggerConsumer",
        ["PublishScheduleCommand"] = "Logic.Worker.Consumers.Workflow.SchedulerTriggerConsumer",
        ["ErrorTriggerEvent"] = "Logic.Worker.Consumers.Workflow.ErrorTriggerConsumer",
        ["PushRequested"] = "DomainService.Notification.Push.PushRequestedConsumer",
        // New (story #258): the shared data transfer jobs, behind the DataTransfer heavy-job gate.
        ["DataTransferJobMessage"] = "Blocks.Hosting.Workers.GatedConsumer`2[[Blocks.DataTransfer.Jobs.DataTransferJobMessage",
    };

    private const string NodeQueue = "blocks_logic_workflow_node_execute_listener";

    /// <summary>The base node queue, then <c>_00</c> to <c>_15</c>: 17 queues.</summary>
    private static readonly string[] NodeQueues =
    [
        NodeQueue,
        NodeQueue + "_00", NodeQueue + "_01", NodeQueue + "_02", NodeQueue + "_03",
        NodeQueue + "_04", NodeQueue + "_05", NodeQueue + "_06", NodeQueue + "_07",
        NodeQueue + "_08", NodeQueue + "_09", NodeQueue + "_10", NodeQueue + "_11",
        NodeQueue + "_12", NodeQueue + "_13", NodeQueue + "_14", NodeQueue + "_15",
    ];

    private const string Topic = "blocks_migration_topic1";

    /// <summary>
    /// The old worker's RabbitMQ subscriptions, in order (queue, prefetch, parallel). The topic is bound like a queue on
    /// RabbitMQ. A node queue stays last: Genesis applies the last prefetch to every consumer on the channel.
    /// </summary>
    private static readonly (string Queue, ushort Prefetch, bool Parallel)[] RabbitMq =
    [
        ("blocks_workflow_email_trigger_listener", 5, false),
        ("blocks_logic_workflow_data_trigger_listener", 10, false),
        ("blocks_logic_action_workflow_listener", 10, false),
        ("blocks_logic_action_function_listener", 10, false),
        ("blocks_logic_workflow_scheduler_trigger_listener", 10, false),
        ("blocks_logic_workflow_error_trigger_listener", 10, false),
        ("blocks_logic_workflow_import_listener", 5, false),
        ("blocks_logic_data_transfer_listener", 5, false),
        ("blocks_email_listener", 5, false),
        ("blocks_mail_status_listener", 5, false),
        (Topic, 5, false),
        ("blocks_notification_push_listener", 5, false),
        .. NodeQueues.Select(q => (q, (ushort)8, true)),
    ];

    /// <summary>The old worker's Service Bus queues, in order. The scheduler registry queue is Scheduler.Worker's.</summary>
    private static readonly string[] AzureQueues =
    [
        .. NodeQueues,
        "blocks_workflow_email_trigger_listener",
        "blocks_logic_workflow_data_trigger_listener",
        "blocks_logic_action_workflow_listener",
        "blocks_logic_action_function_listener",
        "blocks_logic_workflow_scheduler_trigger_listener",
        "blocks_logic_workflow_error_trigger_listener",
        "blocks_logic_workflow_import_listener",
        "blocks_logic_data_transfer_listener",
        "blocks_email_listener",
        "blocks_mail_status_listener",
        "blocks_notification_push_listener",
    ];

    /// <summary>The 9 Functions hosted services (AddFunctionsWorkerServices) the old worker ran.</summary>
    public static readonly string[] FunctionsHostedServices =
    [
        "Functions.DomainService.Consumers.FunctionResultConsumer",
        "Functions.DomainService.Consumers.FunctionOutputActionConsumer",
        "Functions.DomainService.Consumers.FunctionBuildResultConsumer",
        "Functions.DomainService.Consumers.FunctionStaleRunSweeper",
        "Functions.DomainService.Consumers.FunctionDeletionWorker",
        "Functions.DomainService.Consumers.FunctionRunStatsMigration",
        "Functions.DomainService.Consumers.FunctionDeadLetterConsumer",
        "Functions.DomainService.Consumers.FunctionRetryScheduler",
        "Functions.DomainService.Consumers.FunctionStreamTrimmer",
    ];

    private const string Rabbit = "amqp://guest:guest@localhost:5672";
    private const string Azure = "Endpoint=sb://ns.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v";

    [Fact]
    public void Genesis_service_name_is_the_composed_workers()
    {
        // The part runs in the composed worker now (design §5): one name for the process.
        global::Worker.Program.ServiceName.Should().Be("blocks-os-net-react-worker");
    }

    [Fact]
    public void Consumer_table_is_the_9_consumers_of_the_old_worker_and_the_transfer_jobs()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "logic");

        var routes = new RoutingTable(built.Services).Routes;
        routes.Keys.Should().BeEquivalentTo(Consumers.Keys);
        routes.Should().HaveCount(10);

        var registered = built.Services
            .Where(d => d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IConsumer<>))
            .ToList();
        registered.Should().HaveCount(10, "one consumer per message type: the old worker's 9 and the transfer jobs");
        // Logic alone is the only consuming part: each type goes straight to the old worker's consumer (no router).
        built.RoutedHandlers.Should().BeEmpty();
        var table = registered.ToDictionary(d => d.ServiceType.GetGenericArguments()[0].Name, d => d.ImplementationType!.FullName!);
        table.Where(e => e.Key != "DataTransferJobMessage").Should().BeEquivalentTo(Consumers.Where(e => e.Key != "DataTransferJobMessage"));
        table["DataTransferJobMessage"].Should().StartWith(Consumers["DataTransferJobMessage"])
            .And.Contain("Logic.Worker.Consumers.DataTransfer.DataTransferJobConsumer");
    }

    [Fact]
    public void RabbitMq_binds_the_17_node_queues_the_triggers_import_email_mail_status_push_and_the_topic_verbatim()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Rabbit, modules: "logic");
        var config = built.MessageConfiguration;

        config.AzureServiceBusConfiguration.Should().BeNull();
        config.RabbitMqConfiguration!.ConsumerSubscriptions
            .Select(s => (s.QueueName, s.PrefetchCount, s.ParallelProcessing))
            .Should().Equal(RabbitMq);
        config.RabbitMqConfiguration.ConsumerSubscriptions.Should().HaveCount(29);
        config.RabbitMqConfiguration.ConsumerSubscriptions.Select(s => s.QueueName)
            .Where(q => q.StartsWith(NodeQueue, StringComparison.Ordinal)).Should().HaveCount(17);
        config.RabbitMqConfiguration.ConsumerSubscriptions.Select(s => s.QueueName)
            .Should().NotContain("blcoks_logic_scheduler_job_registry_listener", "Scheduler.Worker consumes the registry queue");
    }

    [Fact]
    public void AzureServiceBus_binds_the_same_queues_and_the_topic_verbatim()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Azure, modules: "logic");
        var config = built.MessageConfiguration;

        config.RabbitMqConfiguration.Should().BeNull();
        config.AzureServiceBusConfiguration!.Queues.Should().Equal(AzureQueues);
        config.AzureServiceBusConfiguration.Queues.Should().HaveCount(28);
        config.AzureServiceBusConfiguration.Topics.Should().Equal(Topic);
        config.AzureServiceBusConfiguration.QueuePrefetchCount.Should().Be(40);
        config.AzureServiceBusConfiguration.MaxConcurrentCalls.Should().Be(40);
    }

    [Fact]
    public void Hosted_services_are_exactly_the_old_workers_the_9_Functions_services_included()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "logic");

        // As the old host: the periodic ping, ProxyStatsFlushService (AddProxyServices: the proxy node's traffic counters,
        // flushed with an atomic $inc), NotificationWorker (AddBlocksNotifications, Genesis) and AddFunctionsWorkerServices' 9.
        built.HostedServiceTypes.Select(t => t!.FullName).Should().BeEquivalentTo(
        [
            typeof(PeriodicPingBackgroundService).FullName,
            "Proxy.DomainService.Services.ProxyStatsFlushService",
            "Blocks.Genesis.Notifications.NotificationWorker",
            .. FunctionsHostedServices,
            // New (story #258): the heavy-job gate check, the daily data transfer cleanup and the startup handler check.
            typeof(Blocks.Hosting.Workers.HeavyJobGateCheck).FullName,
            "Blocks.DataTransfer.Jobs.DataTransferRetentionService",
            "Blocks.DataTransfer.Jobs.TransferHandlerStartupCheck",
        ]);
        built.HostedServiceTypes.Should().HaveCount(15, "each hosted service once");
        built.HostedServiceTypes.Select(t => t!.FullName).Where(n => n!.StartsWith("Functions.", StringComparison.Ordinal))
            .Should().HaveCount(9);
    }

    [Fact]
    public void Every_consumer_resolves_from_the_hosts_registrations_with_only_Genesis_services_faked()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "logic");

        // What Genesis ConfigureWorker provides (the database provider, cache, message client, ...) is faked on
        // demand. Nothing else may be missing: the host's own registrations must cover every other dependency.
        var services = new ServiceCollection();
        foreach (var descriptor in built.Services.Where(d => d.ServiceType != typeof(IHostedService)))
        {
            ((ICollection<ServiceDescriptor>)services).Add(descriptor);
        }

        services.AddSingleton<IBlocksSecret>(built.Secret);
        services.AddSingleton(new System.Diagnostics.ActivitySource("Workers.Tests")); // registered by Genesis

        var consumerTypes = built.Services
            .Where(d => d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IConsumer<>))
            .Select(d => d.ServiceType)
            .ToList();
        consumerTypes.Should().HaveCount(10);

        var faked = new List<Type>();
        // Each type's router, and behind it the handler of every queue it routes.
        foreach (var serviceType in consumerTypes.Concat(built.RoutedHandlers.Values.SelectMany(r => r.Values)).Distinct())
        {
            ResolveFakingGenesis(services, serviceType, faked).Should().NotBeNull(serviceType.ToString());
        }

        faked.Should().OnlyContain(t => t.Assembly.GetName().Name == "Blocks.Genesis",
            "only Genesis (ConfigureWorker) services may be missing from the host's own registrations");
    }

    private static object ResolveFakingGenesis(IServiceCollection services, Type serviceType, List<Type> faked)
    {
        const string prefix = "Unable to resolve service for type '";
        for (var attempt = 0; attempt < 80; attempt++)
        {
            using var provider = services.BuildServiceProvider();
            try
            {
                return provider.GetRequiredService(serviceType);
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith(prefix, StringComparison.Ordinal))
            {
                var name = ex.Message[prefix.Length..];
                name = name[..name.IndexOf('\'', StringComparison.Ordinal)];
                var missing = AppDomain.CurrentDomain.GetAssemblies()
                    .SelectMany(Types)
                    .FirstOrDefault(t => t.ToString() == name);
                if (missing is null || !missing.IsInterface || faked.Contains(missing))
                {
                    throw;
                }

                faked.Add(missing);
                // Recursive mocks: a fake database provider hands out fake databases and collections.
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
