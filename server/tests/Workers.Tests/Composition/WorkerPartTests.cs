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

/// <summary>The nine worker parts: their module and area names and the queues each only declares.</summary>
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
            "blocks_logic_data_transfer_listener",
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

    /// <summary>
    /// Os and logic included: the data-cleanup, generic migration and <c>blocks_migration_topic1</c> queues carry nothing
    /// those parts consume, but the old hosts drained them, so they stay consumed (declared only, they would fill up).
    /// </summary>
    [Fact]
    public void Os_data_scheduler_monitor_and_the_lmt_parts_declare_nothing()
    {
        new OsWorkerPart().DeclareOnlyQueues.Should().BeEmpty();
        new DataWorkerPart().DeclareOnlyQueues.Should().BeEmpty();
        new SchedulerWorkerPart().DeclareOnlyQueues.Should().BeEmpty();
        new MonitorWorkerPart().DeclareOnlyQueues.Should().BeEmpty();
        new LmtManagedServiceWorkerPart().DeclareOnlyQueues.Should().BeEmpty();
        new LmtArchiveRestoreWorkerPart().DeclareOnlyQueues.Should().BeEmpty();
    }

    [Fact]
    public void Logic_declares_only_the_function_action_queue_which_the_blocks_functions_service_consumes()
        => new LogicWorkerPart().DeclareOnlyQueues.Should().BeEquivalentTo("blocks_logic_action_function_listener");
}
