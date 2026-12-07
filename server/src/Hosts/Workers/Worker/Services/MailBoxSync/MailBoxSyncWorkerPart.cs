using Blocks.DataAccess;
using Blocks.Distributed;
using Blocks.Genesis;
using Blocks.Genesis.Notifications;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Blocks.Secrets;
using Mail.DomainService.MailboxSync;
using Mail.DomainService.Mails.Office365;
using Mail.DomainService.Mails.Strategies;
using Mail.DomainService.Shared.Utilities;
using Mail.DomainService.Utilities;
using Scheduler.DomainService.Utils;
using Workflow.DomainService.Utils;

namespace MailBoxSync.Worker;

/// <summary>
/// The mailbox sync worker's share of a worker process: polls every inbound mailbox of every tenant and stores new mail
/// (the old logic MailBoxSyncService). No HTTP: the SES event endpoint moves to the Api's logic area.
/// </summary>
public sealed class MailBoxSyncWorkerPart : IWorkerPart
{
    public string Module => "mailboxsync";

    public string Area => Areas.Logic;

    /// <summary>The old service's message configuration, verbatim: it only sends (the email trigger), it consumes nothing.</summary>
    public MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return LogicConstants.GetMessageConfiguration(secret.MessageConnectionString);
    }

    /// <summary>
    /// Every subscription of the old service's configuration (logic's full one): the service registers no consumer and
    /// starts no message worker, it only needs the queues declared to send to them. Logic and Scheduler consume them.
    /// </summary>
    public IReadOnlySet<string> DeclareOnlyQueues { get; } = new HashSet<string>(
    [
        LogicConstants.EmailTriggerQueue,
        LogicConstants.DataTriggerQueue,
        LogicConstants.ActionWorkflowQueue,
        LogicConstants.ActionFunctionQueue,
        LogicConstants.FunctionServiceEventsQueue,
        LogicConstants.SchedulerTriggerQueue,
        LogicConstants.ErrorTriggerQueue,
        LogicConstants.WorkflowImportQueue,
        Blocks.DataTransfer.Jobs.DataTransferQueues.Jobs,
        LogicConstants.LogicMailQueueName,
        CommunicationConstants.MailStatusQueueName,
        LogicConstants.MigrationCompletionTopic,
        NotificationQueues.Push,
        SchedulerConstants.ScheduleJobRegistryQueueName,
        .. LogicConstants.AllNodeQueues,
    ], StringComparer.Ordinal);

    public void AddServices(IServiceCollection services, IConfiguration areaConfiguration, IBlocksSecret secret)
    {
        services.AddHttpClient();
        services.AddSingleton<IMailBoxSyncService, MailBoxSyncService>();
        services.AddSingleton<IMailBoxSyncRepository, MailBoxSyncRepository>();
        services.AddSingleton<IImapClientFactory, MailKitImapClientFactory>();

        // Inbound strategies. A provider with no poller here is refused by the registry before anything
        // connects, rather than by a provider check.
        services.AddSingleton<IInboundMailPoller, AmazonSesImapPoller>();
        services.AddSingleton<IInboundMailPoller, ZohoImapPoller>();
        services.AddSingleton<IInboundMailPoller, GmailImapPoller>();
        services.AddSingleton<IInboundMailPoller, Office365GraphInboxPoller>();

        // Office 365 inbound reads through Graph with a client-credentials token, whose secret lives in
        // Blocks Secrets. The token provider opens its own scope for the scoped ISecretService.
        services.AddBlocksSecrets();
        services.AddBlocksDataAccessOnce();
        // The built-in notification sender (AddBlocksDataAccessOnce) publishes through genesis.
        services.AddBlocksNotifications();
        services.RegisterOffice365TokenServices();
        services.AddHttpClient(Office365GraphInboxSessionFactory.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(100));
        services.AddSingleton<IOffice365GraphInboxSessionFactory, Office365GraphInboxSessionFactory>();
        services.AddSingleton<IInboundMailPollerRegistry, InboundMailPollerRegistry>();

        // Scale-out (design §9.2): one Redis lock per mailbox, so replicas never sync one mailbox at once, and
        // the partial unique index that turns a duplicate-insert race into a caught, ignored duplicate key.
        services.AddBlocksDistributed();
        services.AddSingleton<IInboundMailIndex, InboundMailIndex>();
        services.AddHostedService<MailBoxSyncPoller>();
    }
}
