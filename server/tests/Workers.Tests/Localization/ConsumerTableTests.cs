using System.Reflection;
using Blocks.Genesis;
using Blocks.Hosting.Background;
using FluentAssertions;
using Localization.DomainService.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;

namespace Workers.Tests.LocalizationHost;

/// <summary>Localization.Worker equals the old localization worker: its 9 consumers, its 7 queues (§9.1), its Genesis name.</summary>
public class ConsumerTableTests
{
    public static readonly string[] ConsumedMessages =
    [
        "GenerateUilmFilesEvent", "TranslateAllEvent", "TranslateBlocksLanguageKeyEvent", "TranslateBlocksLanguageKeysEvent",
        "UilmImportEvent", "UilmExportEvent", "EnvironmentDataMigrationEvent", "RecheckGlossaryViolationsEvent",
        "PublishScheduleCommand", "UilmImportAnalysisEvent",
        // Story #258: the localization transfer jobs.
        "DataTransferJobMessage",
    ];

    // Names verbatim.
    private static readonly string[] Queues =
    [
        "eurolm_listener",
        "eurolm_import_export_listener",
        "eurolm_translate_all_keys_listener",
        "eurolm_translate_blocks_language_key_listener",
        "eurolm_translate_blocks_language_keys_listener",
        "eurolm_maintenance_listener",
        "blocks_localization_environment_data_migration_listener",
        "blocks_localization_data_transfer_listener",
    ];

    // Producer only: blocks-os consumes the completion events. RabbitMQ declares the exchange and its queue; this worker
    // does not consume it.
    private const string CompletionTopic = "blocks_migration_topic";

    private static readonly BlocksSecret Rabbit = new() { MessageConnectionString = "amqp://guest:guest@localhost:5672" };
    private static readonly BlocksSecret Azure = new() { MessageConnectionString = "Endpoint=sb://ns.servicebus.windows.net/;SharedAccessKey=y" };

    [Fact]
    public void Genesis_service_name_is_the_composed_workers()
    {
        // The part runs in the composed worker now (design §5): one name for the process.
        global::Worker.Program.ServiceName.Should().Be("blocks-os-net-react-worker");
    }

    [Fact]
    public void Consumer_table_is_the_9_consumers_of_the_old_worker_the_review_analysis_and_the_transfer_jobs()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "localization");

        var routes = new RoutingTable(built.Services).Routes;

        routes.Keys.Should().BeEquivalentTo(ConsumedMessages);
        routes.Should().HaveCount(11);
    }

    [Fact]
    public void RabbitMq_binds_exactly_the_8_queues_and_declares_the_completion_exchange()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Rabbit.MessageConnectionString, modules: "localization");
        var config = built.MessageConfiguration;

        config.AzureServiceBusConfiguration.Should().BeNull();
        config.RabbitMqConfiguration!.ConsumerSubscriptions.Select(s => s.QueueName)
            .Should().BeEquivalentTo([.. Queues, CompletionTopic]);
    }

    [Fact]
    public void AzureServiceBus_binds_exactly_the_8_queues()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Azure.MessageConnectionString, modules: "localization");
        var config = built.MessageConfiguration;

        config.RabbitMqConfiguration.Should().BeNull();
        config.AzureServiceBusConfiguration!.Queues.Should().BeEquivalentTo(Queues);
        config.AzureServiceBusConfiguration.Topics.Should().BeEmpty();
    }

    [Fact]
    public void Hosted_services_are_the_periodic_ping_the_gate_check_and_the_transfer_services()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "localization");

        // New next to the old ping: the heavy-job gate check, which only checks Worker:HeavyJobs:<Kind>:Max at start; and
        // for the transfer jobs (story #258) the notification sender's worker and the one-handler-per-area check.
        built.HostedServiceTypes.Select(t => t!.FullName).Should().Equal(
            typeof(PeriodicPingBackgroundService).FullName,
            typeof(Blocks.Hosting.Workers.HeavyJobGateCheck).FullName,
            "Blocks.Genesis.Notifications.NotificationWorker",
            "Blocks.DataTransfer.Jobs.TransferHandlerStartupCheck");
    }

    [Fact]
    public void The_azure_openai_cap_is_the_distributed_gate()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "localization");

        built.Services.Single(d => d.ServiceType == typeof(IAssistantConcurrencyGate)).ImplementationType!.Name
            .Should().Be("DistributedAssistantConcurrencyGate");
    }

    [Fact]
    public void Every_consumer_resolves_from_the_hosts_registrations()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "localization");

        // What Genesis ConfigureWorker and the rest of the host provide is faked on demand (interfaces only): the
        // host's own registrations must be enough for everything else.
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
        consumerTypes.Should().HaveCount(11);

        // Each type's router, and behind it the handler of every queue it routes.
        foreach (var serviceType in consumerTypes.Concat(built.RoutedHandlers.Values.SelectMany(r => r.Values)).Distinct())
        {
            ResolveFakingMissing(services, serviceType).Should().NotBeNull(serviceType.ToString());
        }
    }

    private static object ResolveFakingMissing(IServiceCollection services, Type serviceType)
    {
        const string prefix = "Unable to resolve service for type '";
        var faked = new List<Type>();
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
