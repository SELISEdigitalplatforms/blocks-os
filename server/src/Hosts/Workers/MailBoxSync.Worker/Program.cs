using Blocks.DataAccess;
using Blocks.Distributed;
using Blocks.Genesis;
using Blocks.Genesis.Notifications;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Blocks.Secrets;
using Mail.DomainService.MailboxSync;
using Mail.DomainService.Mails.Office365;
using Mail.DomainService.Mails.Strategies;
using Mail.DomainService.Shared.Utilities;
using Workflow.DomainService.Utils;

namespace MailBoxSync.Worker;

/// <summary>
/// blocks-logic-mailboxsync: polls every inbound mailbox of every tenant and stores new mail (the old logic
/// MailBoxSyncService). No HTTP: the SES event endpoint moves to the Api's logic area.
/// </summary>
public sealed class Program : IWorkerHost
{
    /// <summary>Unchanged from the old MailBoxSyncService: logs and health-ping rows keep their name.</summary>
    public static string ServiceName => "blocks-logic-mailboxsync";

    public static async Task Main(string[] args)
    {
        var vaultType = ApplicationConfigurations.ResolveVaultType();
        Console.WriteLine($"Using Genesis vault type: {vaultType}");
        var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(ServiceName, vaultType);

        await CreateHostBuilder(args, secret).Build().RunAsync();
    }

    /// <summary>The old service's message configuration, verbatim: it only sends (the email trigger), it consumes nothing.</summary>
    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return LogicConstants.GetMessageConfiguration(secret.MessageConnectionString);
    }

    /// <summary>
    /// What production hands the message configuration to: Genesis <c>ConfigureServices</c>, as the old service did,
    /// and not <c>ConfigureWorker</c>. ConfigureWorker would also start a message worker on every logic queue in the
    /// configuration, taking messages this host has no consumer for away from Logic.Worker.
    /// </summary>
    public static Action<IServiceCollection, MessageConfiguration> GenesisSetup { get; } = ApplicationConfigurations.ConfigureServices;

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) => builder.AddServiceSecretDocument(secret, Areas.Logic))
            .ConfigureServices(services =>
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

                (workerSetup ?? GenesisSetup)(services, CreateMessageConfiguration(secret));
            });
}
