using Blocks.DataAccess;
using Blocks.Genesis;
using Blocks.Genesis.Notifications;
using Blocks.Hosting.Background;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Blocks.Secrets;
using DomainService.Notification.Push;
using Functions.DomainService.Nodes;
using Functions.DomainService.Utils;
using Identifier.DomainService.Shared;
using Logic.Worker.Consumers.Actions;
using Logic.Worker.Consumers.Mail;
using Logic.Worker.Consumers.Workflow;
using Mail.DomainService.Mails;
using Blocks.Extension.DependencyInjection;
using Mail.DomainService.Shared.Utilities;
using Proxy.DomainService;
using Scheduler.DomainService.Models;
using Scheduler.DomainService.Utils;
using Storage.DomainService.Utilities;
using Workflow.DomainService;
using Workflow.DomainService.Actions;
using Workflow.DomainService.Events;
using Workflow.DomainService.Import;
using Workflow.DomainService.Nodes;
using Workflow.DomainService.Nodes.TriggerDataV1;
using Workflow.DomainService.Tracing;
using Workflow.DomainService.Utils;

namespace Logic.Worker;

/// <summary>
/// blocks-logic-worker: workflow node execution (17 node queues) and the workflow triggers (email, data, action, schedule,
/// error), workflow import, queued mail and mail status, mobile push, and the Functions result, retry and sweep services.
/// The registrations are the old logic worker's (import/blocks-logic/server/Worker at the cut-off), moved onto the merged
/// domain services: logic's Identifier and DataAccess copies are os's Identifier and Blocks.DataAccess now (Task 19).
/// </summary>
public sealed class Program : IWorkerHost
{
    /// <summary>Unchanged from the old logic worker: logs, traces and health-ping rows keep their name.</summary>
    public static string ServiceName => "blocks-logic-worker";

    public static async Task Main(string[] args)
    {
        var vaultType = ApplicationConfigurations.ResolveVaultType();
        var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(ServiceName, vaultType);

        await CreateHostBuilder(args, secret).Build().RunAsync();
    }

    /// <summary>
    /// The old worker's queues and topic, verbatim, with their prefetch and parallel settings: everything logic's Api and
    /// MailBoxSyncService send except the schedule registry queue, which Scheduler.Worker consumes.
    /// </summary>
    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return LogicConstants.GetWorkerMessageConfiguration(secret.MessageConnectionString);
    }

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) => builder.AddServiceSecretDocument(secret, Areas.Logic))
            .ConfigureServices((context, services) =>
            {
                // First hosted service: a host without the slug reader's dependencies stops at start, before any
                // consumer runs (registration order is start order).
                services.AddHostedService<WorkflowImportSlugResolverCheck>();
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
                // The import's tenant slug, from the root project store, read with old logic's rule (IsDisabled: false).
                // Genesis's ConfigureWorker supplies both services; a host without them fails here instead of silently
                // importing with no slug (NullWorkflowImportTenantSlugResolver).
                services.AddSingleton<IWorkflowImportTenantSlugResolver>(sp => new ProjectTenantSlugResolver(
                    sp.GetRequiredService<IDbContextProvider>(),
                    sp.GetRequiredService<IBlocksSecret>()));
                services.AddWorkflowExecutionEngine();
                // The Proxy action node resolves IProxyGatewayService here in the worker; AddBlocksSecrets supplies the
                // ISecretService its variable resolver needs for {{$VAR.name}} tokens in a proxy's headers and query.
                services.AddBlocksSecrets();
                // Was AddLogicDataAccess: the Genesis resolver behind the one data-access wrapper, and the built-in
                // notification sender (it publishes through Genesis, so AddBlocksNotifications below is needed too).
                services.AddBlocksDataAccessOnce();
                services.AddProxyServices();
                services.AddSingleton(_ => new NodeQueueLanes());
                services.AddSingleton<IConsumer<AddExcuationNodeEvent>, AddExcuationNodeConsumer>();
                services.AddSingleton<IConsumer<WorkflowImportEvent>, WorkflowImportConsumer>();
                services.AddSingleton<IConsumer<DataChangeEvent>, DataTriggerConsumer>();
                // The Action trigger: one consumer for both logic action queues (workflows and functions).
                services.AddSingleton<IConsumer<BlocksAction>, BlocksActionConsumer>();
                services.AddSingleton<IConsumer<EmailTriggerEvent>, EmailTriggerConsumer>();
                services.AddSingleton<IConsumer<PublishScheduleCommand>, SchedulerTriggerConsumer>();
                services.AddSingleton<IConsumer<ErrorTriggerEvent>, ErrorTriggerConsumer>();
                #endregion

                // Mobile push: Genesis senders queue PushRequested; this worker renders and sends it through FCM.
                services.AddSingleton<IConsumer<PushRequested>, PushRequestedConsumer>();
                services.AddBlocksNotifications();
                services.AddApplicationServices();
                // IScheduleService only (WorkflowService needs it). Hangfire and the schedule registry run in Scheduler.Worker.
                services.AddSchedulerServices();
                services.AddFunctionsServices(context.Configuration);
                services.AddFunctionsWorkerServices();
                services.AddSingleton<INodeExecutor, ActionFunctionNode>();
                services.AddStorageDomainServices();
                services.RegisterBlocksStorageServices();

                // Before Genesis sets up tracing, so it runs ahead of Genesis's exporter (see TraceTagSanitizer).
                TraceTagSanitizer.AddFirst(services);
                (workerSetup ?? ApplicationConfigurations.ConfigureWorker)(services, CreateMessageConfiguration(secret));
            });
}
