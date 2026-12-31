using Blocks.Genesis;
using Blocks.Genesis.Notifications;
using Blocks.Hosting.Background;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Blocks.Secrets;
using Configuration.DomainService.Actions.Transfer;
using Configuration.DomainService.ApiEndpoints.Transfer;
using Configuration.DomainService.DataGateway.Transfer;
using Configuration.DomainService.Integration.Transfer;
using Configuration.DomainService.Mail.Template;
using Configuration.DomainService.Mail.Template.Services;
using Configuration.DomainService.Mail.Template.Transfer;
using Configuration.DomainService.Notification.Propagation;
using Configuration.DomainService.Notification.Push.Transfer;
using Configuration.DomainService.Notification.Transfer;
using Configuration.DomainService.Shared.Utilities;
using Configuration.DomainService.Captcha.Transfer;
using Configuration.DomainService.Storage.Transfer;
using Configuration.DomainService.Webhooks;
using Configuration.DomainService.Webhooks.Transfer;
using Identifier.DomainService.Access.Transfer;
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
using Worker.Services;
using ConfigurationConstants = Configuration.DomainService.Shared.Utilities.Constants;

namespace Os.Worker;

/// <summary>
/// The os worker's share of a worker process: Identifier, Configuration (notification propagation, email templates, transfer jobs)
/// and webhook consumers. <c>BlocksAction</c> (shared with the logic worker) is handled by
/// <see cref="WebhookActionConsumer"/> from the webhook action queue; the composed worker routes it by source queue.
/// </summary>
public sealed class OsWorkerPart : IWorkerPart
{
    public string Module => "os";

    public string Area => Areas.Os;

    public MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        ConfigurationConstants.WithDataTransferQueue(
            ConfigurationConstants.WithEmailTemplateQueue(
                ConfigurationConstants.WithWebhookQueues(
                    ConfigurationConstants.WithNotificationConfigurationQueue(
                        IdentifierConstants.GetMessageConfiguration(secret.MessageConnectionString)))));

    /// <summary>
    /// None. The data-cleanup and generic migration queues carry what the old os worker had no consumer for
    /// (<c>DataCleanupRequest</c>; Identifier's <c>EnvironmentDataMigrationEvent</c>, which the localization part consumes on
    /// its own queue), but the old worker drained them, so they stay consumed: declared only, they would fill up.
    /// </summary>
    public IReadOnlySet<string> DeclareOnlyQueues { get; } = new HashSet<string>(StringComparer.Ordinal);

    public void AddServices(IServiceCollection services, IConfiguration areaConfiguration, IBlocksSecret secret)
    {
        services.AddHttpClient();
        services.AddVerioSystemSettings();

        services.AddHostedService<PeriodicPingBackgroundService>();
        // services.AddHostedService<RestoreUnfinishedProjectBackgroundService>();

        #region Identifier Service Consumers
        // The project setup's billing hook, before AddApplicationServices (which adds its no-op only when none is
        // registered), when billing is configured. The billing driver it calls is registered by Program beside the parts
        // (WorkerBilling); without Billing:Enabled neither is, and the no-op stays.
        if (global::Worker.WorkerBilling.IsConfigured(areaConfiguration))
        {
            services.AddSingleton<IProjectBilling, ProjectBillingAdapter>();
        }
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

        // Mail templates and notification configurations import and export (story #258), on this part's transfer job queue.
        services.AddTransferJobs<OsWorkerPart>(areaConfiguration);
        services.AddMailTemplateTransfer();
        services.AddNotificationConfigTransfer();
        #endregion

        #region Webhook Consumers
        // Actions with the webhook target on, fanned out to the tenant's webhooks, then one job per delivery attempt.
        services.AddActionsAndWebhooks();
        // Action switches and webhooks import and export (story #258), on the transfer job queue added above.
        services.AddActionTransfer();
        services.AddWebhookTransfer();
        // Push settings, API endpoint settings and storage configurations import and export (story #258), same queue.
        services.AddPushSettingsTransfer();
        services.AddApiEndpointSettingsTransfer();
        services.AddStorageConfigTransfer();
        services.AddCaptchaTransfer();
        // Platform data access, IAM roles and permissions, and integrations (export only), same queue.
        services.AddPlatformDataAccessTransfer();
        services.AddIamTransfer();
        services.AddMfaTransfer();
        services.AddAuthenticationTransfer();
        services.AddIntegrationTransfer();
        // BlocksAction is shared with the logic worker: the composed worker takes this registration out and routes the
        // webhook action queue's copies to it (QueueRouter).
        services.AddSingleton<IConsumer<BlocksAction>, WebhookActionConsumer>();
        services.AddSingleton<IConsumer<WebhookFanOutRetry>, WebhookFanOutRetryConsumer>();
        services.AddSingleton<IConsumer<WebhookDeliveryJob>, WebhookDeliveryJobConsumer>();
        #endregion
    }
}
