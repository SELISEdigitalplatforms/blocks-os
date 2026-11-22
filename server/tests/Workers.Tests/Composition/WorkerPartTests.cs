using Blocks.Genesis;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Data.Worker;
using FluentAssertions;
using Lmt.ArchiveRestore.Worker;
using Lmt.ManagedService.Worker;
using Localization.Worker;
using Logic.Worker;
using MailBoxSync.Worker;
using Monitor.Worker;
using Os.Worker;
using Scheduler.Worker;
using Workflow.DomainService.Utils;

namespace Workers.Tests.Composition;

/// <summary>The nine worker parts: their module and area names, the queues each only declares, and the routes of the old hosts.</summary>
public class WorkerPartTests
{
    public static TheoryData<IWorkerPart, string, string> Parts => new()
    {
        { new OsWorkerPart(), "os", Areas.Os },
        { new DataWorkerPart(), "data", Areas.Data },
        { new LocalizationWorkerPart(), "localization", Areas.Localization },
        { new LogicWorkerPart(), "logic", Areas.Logic },
        { new SchedulerWorkerPart(), "scheduler", Areas.Logic },
        { new MailBoxSyncWorkerPart(), "mailboxsync", Areas.Logic },
        { new MonitorWorkerPart(), "monitor", Areas.Monitor },
        { new LmtManagedServiceWorkerPart(), "lmt-managedservice", Areas.Os },
        { new LmtArchiveRestoreWorkerPart(), "lmt-archiverestore", Areas.Os },
    };

    [Theory]
    [MemberData(nameof(Parts))]
    public void Module_and_area_are_the_workers(IWorkerPart part, string module, string area)
    {
        part.Module.Should().Be(module);
        part.Area.Should().Be(area);
    }

    [Fact]
    public void Os_declares_the_data_cleanup_and_generic_migration_queues_only()
    {
        new OsWorkerPart().DeclareOnlyQueues.Should().BeEquivalentTo(
            "blocks_data_cleanup_listener", "blocks_generic_migration_listener");
    }

    [Fact]
    public void Logic_declares_the_migration_topic_only()
    {
        new LogicWorkerPart().DeclareOnlyQueues.Should().BeEquivalentTo("blocks_migration_topic1");
    }

    [Fact]
    public void Localization_declares_the_migration_completion_queue_only()
    {
        new LocalizationWorkerPart().DeclareOnlyQueues.Should().BeEquivalentTo("blocks_migration_topic");
    }

    [Fact]
    public void MailBoxSync_declares_every_queue_it_binds()
    {
        string[] expected =
        [
            "blocks_workflow_email_trigger_listener",
            "blocks_logic_workflow_data_trigger_listener",
            "blocks_logic_action_workflow_listener",
            "blocks_logic_action_function_listener",
            "blocks_logic_workflow_scheduler_trigger_listener",
            "blocks_logic_workflow_error_trigger_listener",
            "blocks_logic_workflow_import_listener",
            "blocks_email_listener",
            "blocks_mail_status_listener",
            "blocks_migration_topic1",
            "blocks_notification_push_listener",
            "blcoks_logic_scheduler_job_registry_listener",
            .. LogicConstants.AllNodeQueues,
        ];

        var declared = new MailBoxSyncWorkerPart().DeclareOnlyQueues;
        declared.Should().BeEquivalentTo(expected);

        var bound = new MailBoxSyncWorkerPart()
            .CreateMessageConfiguration(new BlocksSecret { MessageConnectionString = WorkerHostFactory.RabbitConnection })
            .RabbitMqConfiguration!.ConsumerSubscriptions.Select(s => s.QueueName);
        bound.Should().BeSubsetOf(declared);
    }

    [Fact]
    public void Data_scheduler_monitor_and_the_lmt_parts_declare_nothing()
    {
        new DataWorkerPart().DeclareOnlyQueues.Should().BeEmpty();
        new SchedulerWorkerPart().DeclareOnlyQueues.Should().BeEmpty();
        new MonitorWorkerPart().DeclareOnlyQueues.Should().BeEmpty();
        new LmtManagedServiceWorkerPart().DeclareOnlyQueues.Should().BeEmpty();
        new LmtArchiveRestoreWorkerPart().DeclareOnlyQueues.Should().BeEmpty();
    }

    [Fact]
    public void Every_old_host_builds_a_routing_table_without_a_duplicate_route()
    {
        Build<Os.Worker.Program>();
        Build<Data.Worker.Program>();
        Build<Localization.Worker.Program>();
        Build<Logic.Worker.Program>();
        Build<Scheduler.Worker.Program>();
        Build<MailBoxSync.Worker.Program>();
        Build<Monitor.Worker.Program>();
        Build<Lmt.ManagedService.Worker.Program>();
        Build<Lmt.ArchiveRestore.Worker.Program>();
    }

    [Fact]
    public void The_shared_message_types_route_to_the_hosts_IConsumer_registration()
    {
        AssertRoute<Os.Worker.Program>("BlocksAction");
        AssertRoute<Logic.Worker.Program>("BlocksAction");
        AssertRoute<Logic.Worker.Program>("PublishScheduleCommand");
        AssertRoute<Localization.Worker.Program>("PublishScheduleCommand");
    }

    private static void Build<TProgram>() where TProgram : IWorkerHost
    {
        using var built = WorkerHostFactory.BuildFor<TProgram>();
        var build = () => new RoutingTable(built.Services);
        build.Should().NotThrow(typeof(TProgram).FullName);
    }

    private static void AssertRoute<TProgram>(string messageName) where TProgram : IWorkerHost
    {
        using var built = WorkerHostFactory.BuildFor<TProgram>();
        var route = new RoutingTable(built.Services).Routes[messageName];
        route.ConsumerType.IsGenericType.Should().BeTrue();
        route.ConsumerType.GetGenericTypeDefinition().Should().Be(typeof(IConsumer<>));
    }
}
