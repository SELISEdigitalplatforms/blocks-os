using Blocks.Genesis;
using FluentAssertions;

namespace Workers.Tests.LmtHost;

/// <summary>The two LMT workers keep their Genesis names and the queues of the old workers (§9.1).</summary>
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
    public void Genesis_service_names_are_unchanged()
    {
        global::Lmt.ManagedService.Worker.Program.ServiceName.Should().Be("blocks-lmt-managedservice-worker");
        global::Lmt.ArchiveRestore.Worker.Program.ServiceName.Should().Be("blocks-os-lmt-cold-archive-restore-worker");
    }

    [Fact]
    public void ArchiveRestore_binds_the_five_lmt_queues_on_RabbitMq()
    {
        using var built = WorkerHostFactory.BuildFor<global::Lmt.ArchiveRestore.Worker.Program>(messageConnectionString: Rabbit.MessageConnectionString);
        var config = built.MessageConfiguration;

        config.RabbitMqConfiguration!.ConsumerSubscriptions.Select(s => s.QueueName).Should().BeEquivalentTo(ArchiveRestoreQueues);
    }

    [Fact]
    public void ArchiveRestore_binds_the_five_lmt_queues_on_AzureServiceBus()
    {
        using var built = WorkerHostFactory.BuildFor<global::Lmt.ArchiveRestore.Worker.Program>(messageConnectionString: Azure.MessageConnectionString);
        var config = built.MessageConfiguration;

        config.AzureServiceBusConfiguration!.Queues.Should().BeEquivalentTo(ArchiveRestoreQueues);
        config.AzureServiceBusConfiguration.Topics.Should().BeEmpty();
    }

    [Fact]
    public void ManagedService_binds_no_genesis_queue()
    {
        using var built = WorkerHostFactory.BuildFor<global::Lmt.ManagedService.Worker.Program>(messageConnectionString: Rabbit.MessageConnectionString);
        var config = built.MessageConfiguration;

        config.RabbitMqConfiguration.Should().BeNull();
        config.AzureServiceBusConfiguration.Should().BeNull();
    }

    [Fact]
    public void Hosts_build_with_their_consumers_registered()
    {
        using var archive = WorkerHostFactory.BuildFor<global::Lmt.ArchiveRestore.Worker.Program>();
        using var managed = WorkerHostFactory.BuildFor<global::Lmt.ManagedService.Worker.Program>();

        new RoutingTable(archive.Services).Routes.Keys.Should().BeEquivalentTo(
            ["PublishScheduleCommand", "RunBackupCommand", "RunCleanupCommand", "RunHydrationCheckCommand", "ArchiveRestoreMessage", "ColdRestoreMessage"]);
        managed.Services.Any(d => d.ImplementationType == typeof(global::Lmt.ManagedService.Worker.LmtWorker)).Should().BeTrue();
    }

    [Fact]
    public void Hosted_services_are_pinned()
    {
        using var managed = WorkerHostFactory.BuildFor<global::Lmt.ManagedService.Worker.Program>();
        using var archive = WorkerHostFactory.BuildFor<global::Lmt.ArchiveRestore.Worker.Program>();

        managed.HostedServiceTypes.Should().Equal([typeof(global::Lmt.ManagedService.Worker.LmtWorker)]);
        archive.HostedServiceTypes.Should().BeEmpty("the archive/restore worker registers consumers only");
    }
}
