using Blocks.Genesis;
using Blocks.Genesis.Notifications;
using Blocks.Hosting.Background;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Blocks.Secrets;
using Configuration.DomainService.Mail.Template;
using Configuration.DomainService.Mail.Template.Services;
using Configuration.DomainService.Notification.Propagation;
using Configuration.DomainService.Shared.Utilities;
using Configuration.DomainService.Webhooks;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Identifier.DomainService.Shared.Dtos;
using Identifier.DomainService.Shared.Entities;
using Os.Worker.Consumers.Identifier;
using Os.Worker.Consumers.Mail;
using Os.Worker.Consumers.Migration;
using Os.Worker.Consumers.Notification;
using Os.Worker.Consumers.Webhooks;
using ConfigurationConstants = Configuration.DomainService.Shared.Utilities.Constants;

namespace Os.Worker;

/// <summary>
/// The os worker's share of a worker process: Identifier, Configuration (notification propagation, email templates)
/// and webhook consumers. <c>BlocksAction</c> is handled by <see cref="WebhookActionConsumer"/>; the host that wants
/// it routed adds <c>IConsumer&lt;BlocksAction&gt;</c> itself (the type is shared with the logic worker).
/// </summary>
public sealed class OsWorkerPart : IWorkerPart
{
    public string Module => "os";

    public string Area => Areas.Os;

    public MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        ConfigurationConstants.WithEmailTemplateQueue(
            ConfigurationConstants.WithWebhookQueues(
                ConfigurationConstants.WithNotificationConfigurationQueue(
                    IdentifierConstants.GetMessageConfiguration(secret.MessageConnectionString))));

    /// <summary>
    /// Both queues are bound by the old os worker, which has no consumer for what is sent on them:
    /// <c>DataCleanupRequest</c> (Api's data-cleanup endpoint) and Identifier's <c>EnvironmentDataMigrationEvent</c> to the
    /// generic migration queue (the Localization worker consumes that type on its own queue, not this one).
    /// </summary>
    public IReadOnlySet<string> DeclareOnlyQueues { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        IdentifierConstants.DataCleanupQueue,
        IdentifierConstants.GenericMigrationQueue,
    };

    public void AddServices(IServiceCollection services, IConfiguration areaConfiguration, IBlocksSecret secret)
    {
        services.AddHttpClient();
        services.AddVerioSystemSettings();

        services.AddHostedService<PeriodicPingBackgroundService>();
        // services.AddHostedService<RestoreUnfinishedProjectBackgroundService>();

        #region Identifier Service Consumers
        services.AddApplicationServices();
        // The migration-failed notification goes through the Genesis publisher.
        services.AddBlocksNotifications();
        // Project create makes the default data-source secret (Identifier DataGatewayRootProvisioner).
        services.AddBlocksSecrets();
        services.AddSingleton<IConsumer<Tenant>, ConfigureProjectConsumer>();
        services.AddSingleton<IConsumer<DisableDomainBindingRequest>, DisableDomainBindingConsumer>();
        services.AddSingleton<IConsumer<RestoreProjectRequest>, RestoreProjectConsumer>();
        services.AddSingleton<IConsumer<ConfigureDomainRequest>, DomainConfigureConsumer>();
        services.AddSingleton<IConsumer<UpdateResourceUsageCommand_Identifier>, UpdateResourceUsageConsumer>();
        services.AddSingleton<IConsumer<CreateUserByEmailPostEvent>, CreateUserByEmailPostConsumer>();
        services.AddSingleton<IConsumer<MigrationCompletionEvent>, MigrationCompletionConsumer>();
        #endregion

        #region Configuration Service Consumers
        // Root built-in notification config changes, copied to the seed database and every other tenant.
        services.AddSingleton<INotificationConfigurationPropagator, NotificationConfigurationPropagator>();
        services.AddSingleton<IConsumer<BuiltInNotificationConfigurationChangedEvent>, BuiltInNotificationConfigurationConsumer>();
        // A Default organization template copied to organizations (SPEC33), queued by the Mail API.
        services.AddEmailTemplateCopyJob();
        services.AddSingleton<IConsumer<EmailTemplateCopyCommand>, EmailTemplateCopyConsumer>();
        // The organizations' copies of a deleted Default template (SPEC34), on the same queue. The repository and
        // organization reader come from AddEmailTemplateCopyJob.
        services.AddSingleton<IEmailTemplateDeleteJob, EmailTemplateDeleteJob>();
        services.AddSingleton<IConsumer<EmailTemplateDeleteCommand>, EmailTemplateDeleteConsumer>();
        #endregion

        #region Webhook Consumers
        // Actions with the webhook target on, fanned out to the tenant's webhooks, then one job per delivery attempt.
        services.AddActionsAndWebhooks();
        // BlocksAction is shared with the logic worker: the host adds IConsumer<BlocksAction> for this handler. By factory, so the
        // Genesis routing table sees one route (the host's), not two.
        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<WebhookActionConsumer>(sp));
        services.AddSingleton<IConsumer<WebhookFanOutRetry>, WebhookFanOutRetryConsumer>();
        services.AddSingleton<IConsumer<WebhookDeliveryJob>, WebhookDeliveryJobConsumer>();
        #endregion
    }
}
