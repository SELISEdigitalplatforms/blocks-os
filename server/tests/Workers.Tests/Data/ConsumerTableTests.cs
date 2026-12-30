using System.Diagnostics;
using Blocks.Genesis;
using Blocks.Hosting.Background;
using DataGateway.DomainService.Models.Events;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Storage.DomainService.Storage;

namespace Workers.Tests.DataHost;

/// <summary>
/// Data.Worker equals the old data worker where it ever ran: its three consumers, its two queues (§9.1), its Genesis
/// name, its hosted services. <c>MigrationCompletionEvent</c> is not consumed (never ran: the old worker bound neither
/// queue it is sent on). New since: the schema data export's consumer (#345) and the data import's (#385), on the same import/export queue.
/// </summary>
public class ConsumerTableTests
{
    public static readonly string[] ConsumedMessages = ["SchemaExportEvent", "SchemaImportEvent", "CreateDefaultDirectoryEvent", "SchemaDataExportEvent", "DataImportEvent",
        // Environment migration: the schemas step runs as a transfer job on the import/export queue.
        "DataTransferJobMessage"];

    // Names verbatim.
    private static readonly string[] Queues = ["blocks_uds_import_export_listener", "blocks_storage_listener"];

    private static readonly BlocksSecret Rabbit = new() { MessageConnectionString = "amqp://guest:guest@localhost:5672" };
    private static readonly BlocksSecret Azure = new() { MessageConnectionString = "Endpoint=sb://ns.servicebus.windows.net/;SharedAccessKey=y" };

    [Fact]
    public void Genesis_service_name_is_the_composed_workers()
    {
        // The part runs in the composed worker now (design §5): one name for the process.
        global::Worker.Program.ServiceName.Should().Be("blocks-os-net-react-worker");
    }

    [Fact]
    public void Consumer_table_is_the_three_consumers_that_ran_and_the_data_export_and_import_and_not_the_migration_completion_one()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "data");

        var routes = new RoutingTable(built.Services).Routes;

        routes.Keys.Should().BeEquivalentTo(ConsumedMessages);
        routes.Should().HaveCount(6).And.NotContainKey(nameof(MigrationCompletionEvent));
    }

    [Fact]
    public void RabbitMq_binds_exactly_the_two_queues()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Rabbit.MessageConnectionString, modules: "data");
        var config = built.MessageConfiguration;

        config.AzureServiceBusConfiguration.Should().BeNull();
        config.RabbitMqConfiguration!.ConsumerSubscriptions.Select(s => s.QueueName).Should().BeEquivalentTo(Queues);
    }

    [Fact]
    public void AzureServiceBus_binds_exactly_the_two_queues_and_no_topic()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(messageConnectionString: Azure.MessageConnectionString, modules: "data");
        var config = built.MessageConfiguration;

        config.RabbitMqConfiguration.Should().BeNull();
        config.AzureServiceBusConfiguration!.Queues.Should().BeEquivalentTo(Queues);
        (config.AzureServiceBusConfiguration.Topics ?? []).Should().BeEmpty();
    }

    [Fact]
    public void Hosted_services_are_the_old_ones_the_gate_check_and_the_after_write_queue()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "data");

        // The ping and the two off-by-default migration jobs, in the old registration order; the notification worker
        // comes from AddBlocksNotifications (Genesis) via RegisterSchemaServices. New: the heavy-job gate check, added
        // with the schema import/export gates, which only checks Worker:HeavyJobs:<Kind>:Max at start. New with the data
        // import (#385): the gateway's after-write queue, which runs change events and write notifications after commit.
        built.HostedServiceTypes.Select(t => t!.FullName).Should().Equal(
            typeof(PeriodicPingBackgroundService).FullName,
            typeof(Data.Worker.Jobs.DataSourceSecretMigrationJob).FullName,
            typeof(Data.Worker.Jobs.StorageConfigMigrationJob).FullName,
            typeof(Blocks.Hosting.Workers.HeavyJobGateCheck).FullName,
            "Blocks.Genesis.Notifications.NotificationWorker",
            typeof(DataGateway.DomainService.Services.AfterWriteQueue).FullName);
    }

    [Fact]
    public void Every_consumer_resolves_from_the_hosts_registrations()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>(modules: "data");

        var services = new ServiceCollection();
        foreach (var descriptor in built.Services.Where(d => d.ServiceType != typeof(IHostedService)))
        {
            ((ICollection<ServiceDescriptor>)services).Add(descriptor);
        }

        services.AddSingleton<IBlocksSecret>(built.Secret);
        services.AddSingleton(new ActivitySource("Workers.Tests")); // registered by Genesis

        var consumerTypes = built.Services
            .Where(d => d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IConsumer<>))
            .Select(d => d.ServiceType)
            .ToList();
        consumerTypes.Select(t => t.GetGenericArguments()[0]).Should().BeEquivalentTo(
            [typeof(SchemaExportEvent), typeof(SchemaImportEvent), typeof(CreateDefaultDirectoryEvent), typeof(SchemaDataExportEvent), typeof(DataImportEvent), typeof(Blocks.DataTransfer.Jobs.DataTransferJobMessage)]);

        foreach (var consumerType in consumerTypes)
        {
            ConsumerResolver.ResolveFakingMissing(services, consumerType).Should().NotBeNull(consumerType.ToString());
        }
    }
}
