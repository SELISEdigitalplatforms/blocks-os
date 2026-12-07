using Blocks.DataAccess;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using Blocks.Genesis.Notifications;
using Blocks.Hosting.Background;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Blocks.Secrets;
using Configuration.DomainService.Organizations;
using Microsoft.Extensions.DependencyInjection.Extensions;
using DomainService.Notification.Push;
using Functions.DomainService.Nodes;
using Functions.DomainService.Utils;
using Identifier.DomainService.Shared;
using Functions.DomainService.TenantApp.Events;
using Logic.Worker.Consumers.Actions;
using Logic.Worker.Consumers.DataTransfer;
using Logic.Worker.Consumers.Functions;
using Logic.Worker.Consumers.Mail;
using Logic.Worker.Consumers.Workflow;
using Mail.DomainService.Mails;
using Blocks.Extension.DependencyInjection;
using Mail.DomainService.Shared.Utilities;
using Proxy.DomainService;
using Scheduler.DomainService.Models;
using Scheduler.DomainService.Transfer;
using Scheduler.DomainService.Utils;
using Storage.DomainService.Utilities;
using Workflow.DomainService;
using Workflow.DomainService.Actions;
using Workflow.DomainService.Events;
using Workflow.DomainService.Import;
using Workflow.DomainService.Nodes;
using Workflow.DomainService.Nodes.TriggerDataV1;
using Workflow.DomainService.Tracing;
using Workflow.DomainService.Transfer;
using Workflow.DomainService.Utils;

namespace Logic.Worker;

/// <summary>
/// The logic worker's share of a worker process: workflow node execution (17 node queues) and the workflow triggers
/// (email, data, action, schedule, error), workflow import, queued mail and mail status, mobile push, and the Functions
/// services: the blocks-functions service events (deploy result, monitor data), the run grant request consumer, the snapshot backfill. The registrations are the old logic worker's (import/blocks-logic/server/Worker at
/// the cut-off), moved onto the merged domain services: logic's Identifier and DataAccess copies are os's Identifier and
/// Blocks.DataAccess now (Task 19). <c>BlocksAction</c> is handled by <see cref="BlocksActionConsumer"/> and
/// <c>PublishScheduleCommand</c> by <see cref="SchedulerTriggerConsumer"/>; both type names are shared with other
/// workers, and the composed worker routes them by source queue.
/// </summary>
public sealed class LogicWorkerPart : IWorkerPart
{
    public string Module => "logic";

    public string Area => Areas.Logic;

    /// <summary>
    /// The old worker's queues and topic, verbatim, with their prefetch and parallel settings: everything logic's Api and
    /// MailBoxSyncService send except the schedule registry queue, which Scheduler.Worker consumes.
    /// </summary>
    public MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return LogicConstants.GetWorkerMessageConfiguration(secret.MessageConnectionString);
    }

    /// <summary>
    /// None. The migration completion topic queue (<c>blocks_migration_topic1</c>) carries <c>MigrationCompletionEvent</c>,
    /// which this part has no consumer for (the os part consumes it from its own topic queue), but the old worker drained
    /// it, so it stays consumed: declared only, it would fill up. <c>blocks_mail_status_listener</c> carries
    /// <c>MailSentEvent</c>, which no part registers a consumer for either; the old worker bound it deliberately.
    /// </summary>
    public IReadOnlySet<string> DeclareOnlyQueues { get; } = new HashSet<string>(StringComparer.Ordinal);

    public void AddServices(IServiceCollection services, IConfiguration areaConfiguration, IBlocksSecret secret)
    {
        services.AddHttpClient();
        services.AddVerioSystemSettings();
        services.AddHostedService<PeriodicPingBackgroundService>();

        #region Mail
        services.AddSingleton<IConsumer<SendMail>, SendConsumer>();
        services.AddSingleton<ISendMailService, SendMailService>();
        services.AddSingleton<SmtpClientProvider>();
        services.AddSingleton<MicrosoftSmtpClient>();
        services.AddSingleton<MailKitSmtpClient>();
        // The outbound senders are idempotent registrations: AddApplicationServices does not add a second set.
        services.RegisterAllMailApplicationServices();
        #endregion

        #region Workflow
        services.AddWorkflowExecutionEngine();
        // The Proxy action node resolves IProxyGatewayService here in the worker; AddBlocksSecrets supplies the
        // ISecretService its variable resolver needs for {{$VAR.name}} tokens in a proxy's headers and query.
        services.AddBlocksSecrets();
        // The shared import and export helper (story #258): the transfer jobs run in this part.
        services.AddDataTransfer(areaConfiguration);
        // The transfer jobs: one gated consumer (Worker:HeavyJobs:DataTransfer:Max, default 2) and the daily cleanup.
        services.AddDataTransferJobs();
        services.AddGatedConsumer<DataTransferJobMessage, DataTransferJobConsumer>(DataTransferQueues.GateKind);
        services.AddHostedService<DataTransferRetentionService>();
        // Workflow export and import jobs (story #258): the two handlers, the field rules and the target lookups. The
        // organization reader is os's (AddEmailTemplateCopyJob); added here too when the logic part runs alone.
        services.AddWorkflowTransfer();
        services.AddTransferExportHandler<WorkflowExportHandler>();
        services.AddTransferImportHandler<WorkflowImportApplyHandler>();
        services.TryAddScoped<IWorkflowImportTargetReader, Api.Composition.Logic.WorkflowImportTargetReader>();
        services.TryAddSingleton<IOrganizationReader, OrganizationReader>();
        // Schedule export and import jobs (story #258); the services they use come from AddSchedulerServices.
        services.AddTransferExportHandler<ScheduleExportHandler>();
        services.AddTransferImportHandler<ScheduleImportApplyHandler>();
        // Was AddLogicDataAccess: the Genesis resolver behind the one data-access wrapper, and the built-in
        // notification sender (it publishes through Genesis, so AddBlocksNotifications below is needed too).
        services.AddBlocksDataAccessOnce();
        services.AddProxyServices();
        services.AddSingleton(_ => new NodeQueueLanes());
        services.AddSingleton<IConsumer<AddExcuationNodeEvent>, AddExcuationNodeConsumer>();
        services.AddSingleton<IConsumer<WorkflowImportEvent>, WorkflowImportConsumer>();
        services.AddSingleton<IConsumer<DataChangeEvent>, DataTriggerConsumer>();
        // The Action trigger: one consumer for both logic action queues (workflows and functions).
        // BlocksAction is shared with the os worker: the composed worker routes this part's action queues to it.
        services.AddSingleton<IConsumer<BlocksAction>, BlocksActionConsumer>();
        services.AddSingleton<IConsumer<EmailTriggerEvent>, EmailTriggerConsumer>();
        // The PublishScheduleCommand name is shared with the localization worker: routed by source queue in the composed worker.
        services.AddSingleton<IConsumer<PublishScheduleCommand>, SchedulerTriggerConsumer>();
        services.AddSingleton<IConsumer<ErrorTriggerEvent>, ErrorTriggerConsumer>();
        #endregion

        // Mobile push: Genesis senders queue PushRequested; this worker renders and sends it through FCM.
        services.AddSingleton<IConsumer<PushRequested>, PushRequestedConsumer>();
        services.AddBlocksNotifications();
        services.AddApplicationServices();
        // IScheduleService only (WorkflowService needs it). Hangfire and the schedule registry run in Scheduler.Worker.
        services.AddSchedulerServices();
        services.AddFunctionsServices(areaConfiguration);
        services.AddFunctionsWorkerServices();
        // The blocks-functions service's events (queue blocks_logic_function_service_events).
        services.AddSingleton<IConsumer<FunctionDeployFinished>, FunctionDeployFinishedConsumer>();
        services.AddSingleton<IConsumer<FunctionServiceMonitor>, FunctionServiceMonitorConsumer>();
        services.AddSingleton<IConsumer<FunctionTenantMinutes>, FunctionTenantMinutesConsumer>();
        services.AddSingleton<INodeExecutor, ActionFunctionNode>();
        services.AddSingleton<INodeExecutor, ActionFunctionLegacyNode>();
        services.AddStorageDomainServices();
        services.RegisterBlocksStorageServices();

        // Before Genesis sets up tracing, so it runs ahead of Genesis's exporter (see TraceTagSanitizer).
        TraceTagSanitizer.AddFirst(services);
    }
}
