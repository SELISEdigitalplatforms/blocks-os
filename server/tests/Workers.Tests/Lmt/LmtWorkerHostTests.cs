using Blocks.Genesis;
using FluentAssertions;

namespace Workers.Tests.LmtHost;

/// <summary>
/// The LMT worker (design §1, §5): one host, <c>blocks-os-net-react-lmt-worker</c>, running both old LMT workers' parts,
/// with the archive-restore worker's queues (§9.1); the managed-service part binds none.
/// </summary>
public class LmtWorkerHostTests
{
    private static readonly string[] ArchiveRestoreQueues =
    [
        "log_trace_backup_queue",
        "blocks-cold-restore-queue",
        "blocks-archive-restore-queue",
        "lmt-cleanup-queue",
        "lmt-hydration-check-queue",
    ];

    private static readonly BlocksSecret Rabbit = new() { MessageConnectionString = "amqp://guest:guest@localhost:5672" };
    private static readonly BlocksSecret Azure = new() { MessageConnectionString = "Endpoint=sb://ns.servicebus.windows.net/;SharedAccessKey=y" };

    [Fact]
    public void Genesis_service_name_is_the_lmt_workers()
    {
        global::Lmt.Worker.Program.ServiceName.Should().Be("blocks-os-net-react-lmt-worker");
    }

    [Fact]
    public void Binds_the_five_archive_restore_queues_on_RabbitMq()
    {
        using var built = WorkerHostFactory.BuildFor<global::Lmt.Worker.Program>(messageConnectionString: Rabbit.MessageConnectionString);
        var config = built.MessageConfiguration;

        config.RabbitMqConfiguration!.ConsumerSubscriptions.Select(s => s.QueueName).Should().BeEquivalentTo(ArchiveRestoreQueues);
    }

    [Fact]
    public void Binds_the_five_archive_restore_queues_on_AzureServiceBus()
    {
        using var built = WorkerHostFactory.BuildFor<global::Lmt.Worker.Program>(messageConnectionString: Azure.MessageConnectionString);
        var config = built.MessageConfiguration;

        config.AzureServiceBusConfiguration!.Queues.Should().BeEquivalentTo(ArchiveRestoreQueues);
        config.AzureServiceBusConfiguration.Topics.Should().BeEmpty();
    }

    [Fact]
    public void ManagedService_part_binds_no_genesis_queue()
    {
        var config = new global::Lmt.ManagedService.Worker.LmtManagedServiceWorkerPart().CreateMessageConfiguration(Rabbit);

        config.RabbitMqConfiguration.Should().BeNull();
        config.AzureServiceBusConfiguration.Should().BeNull();
    }

    [Fact]
    public void Host_builds_with_both_parts_consumers_registered()
    {
        using var built = WorkerHostFactory.BuildFor<global::Lmt.Worker.Program>();

        new RoutingTable(built.Services).Routes.Keys.Should().BeEquivalentTo(
            ["PublishScheduleCommand", "RunBackupCommand", "RunCleanupCommand", "RunHydrationCheckCommand", "ArchiveRestoreMessage", "ColdRestoreMessage"]);
        built.Services.Any(d => d.ImplementationType == typeof(global::Lmt.ManagedService.Worker.LmtWorker)).Should().BeTrue();
    }

    [Fact]
    public void Hosted_services_are_pinned()
    {
        using var built = WorkerHostFactory.BuildFor<global::Lmt.Worker.Program>();

        // The managed-service part's worker; the archive/restore part registers consumers only.
        built.HostedServiceTypes.Should().Equal([typeof(global::Lmt.ManagedService.Worker.LmtWorker)]);
    }
}
