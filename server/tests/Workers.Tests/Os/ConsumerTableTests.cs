using Blocks.Genesis;
using FluentAssertions;
using System.Reflection;
using Blocks.Hosting.Background;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;

namespace Workers.Tests.OsHost;

/// <summary>Os.Worker equals the old os worker (its 13 consumers, its queues and topic, §9.1, its Genesis name) plus the transfer jobs (story #258).</summary>
public class ConsumerTableTests
{
    public static readonly string[] ConsumedMessages =
    [
        "Tenant", "DisableDomainBindingRequest", "RestoreProjectRequest", "ConfigureDomainRequest",
        "UpdateResourceUsageCommand_Identifier", "CreateUserByEmailPostEvent", "MigrationCompletionEvent",
        "BuiltInNotificationConfigurationChangedEvent", "EmailTemplateCopyCommand", "EmailTemplateDeleteCommand",
        "BlocksAction", "WebhookFanOutRetry", "WebhookDeliveryJob",
        // Story #258: the os transfer jobs (mail templates, notification configurations).
        "DataTransferJobMessage",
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
        "blocks_os_data_transfer_listener",
    ];

    private const string Topic = "blocks_migration_topic";

    private static readonly BlocksSecret Rabbit = new() { MessageConnectionString = "amqp://guest:guest@localhost:5672" };
    private static readonly BlocksSecret Azure = new() { MessageConnectionString = "Endpoint=sb://ns.servicebus.windows.net/;SharedAccessKey=y" };

    [Fact]
    public void Genesis_service_name_is_the_composed_workers()
    {
        // The part runs in the composed worker now (design §5): one name for the process.
        global::Worker.Program.ServiceName.Should().Be("blocks-os-net-react-worker");
    }

    [Fact]
    public void Consumer_table_is_the_13_consumers_of_the_old_worker_and_the_transfer_jobs()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "os");

        var routes = new RoutingTable(built.Services).Routes;

        routes.Keys.Should().BeEquivalentTo(ConsumedMessages);
        routes.Should().HaveCount(14);
    }

    [Fact]
    public void RabbitMq_binds_exactly_the_queues_and_the_topic()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Rabbit.MessageConnectionString, modules: "os");
        var config = built.MessageConfiguration;

        config.AzureServiceBusConfiguration.Should().BeNull();
        config.RabbitMqConfiguration!.ConsumerSubscriptions.Select(s => s.QueueName)
            .Should().BeEquivalentTo([.. Queues, Topic]);
    }

    [Fact]
    public void AzureServiceBus_binds_exactly_the_queues_and_the_topic()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Azure.MessageConnectionString, modules: "os");
        var config = built.MessageConfiguration;

        config.RabbitMqConfiguration.Should().BeNull();
        config.AzureServiceBusConfiguration!.Queues.Should().BeEquivalentTo(Queues);
        config.AzureServiceBusConfiguration.Topics.Should().BeEquivalentTo([Topic]);
    }

    [Fact]
    public void Hosted_services_are_exactly_the_periodic_ping_the_notification_worker_and_the_transfer_services()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "os");

        // NotificationWorker comes from AddBlocksNotifications (Genesis), as in the old host; for the transfer jobs
        // (story #258) the heavy-job gate check and the one-handler-per-area check.
        built.HostedServiceTypes.Select(t => t!.FullName).Should().Equal(
            typeof(PeriodicPingBackgroundService).FullName,
            "Blocks.Genesis.Notifications.NotificationWorker",
            typeof(Blocks.Hosting.Workers.HeavyJobGateCheck).FullName,
            "Blocks.DataTransfer.Jobs.TransferHandlerStartupCheck");
        built.HostedServiceTypes.Should().NotContain(typeof(Os.Worker.RestoreUnfinishedProjectBackgroundService));
    }

    [Fact]
    public void Every_consumer_resolves_from_the_hosts_registrations()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "os");

        // What Genesis ConfigureWorker and the rest of the host provide is faked on demand (interfaces only): the
        // host's own registrations must be enough for everything else, as in EmailTemplateCopyWiringTests.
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
        consumerTypes.Should().HaveCount(14);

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
                var fake = mock.Object;
                services.AddSingleton(missing, fake);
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
