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

/// <summary>blocks-os-worker: Identifier, Configuration (notification propagation, email templates) and webhook consumers.</summary>
public sealed class Program : IWorkerHost
{
    /// <summary>Unchanged from the old os worker: logs and health-ping rows keep their name.</summary>
    public static string ServiceName => "blocks-os-worker";

    public static async Task Main(string[] args)
    {
        var vaultType = ApplicationConfigurations.ResolveVaultType();
        var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(ServiceName, vaultType);

        await CreateHostBuilder(args, secret).Build().RunAsync();
    }

    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        ConfigurationConstants.WithEmailTemplateQueue(
            ConfigurationConstants.WithWebhookQueues(
                ConfigurationConstants.WithNotificationConfigurationQueue(
                    IdentifierConstants.GetMessageConfiguration(secret.MessageConnectionString))));

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) => builder.AddServiceSecretDocument(secret, Areas.Os))
            .ConfigureServices(services =>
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
                services.AddSingleton<IConsumer<BlocksAction>, WebhookActionConsumer>();
                services.AddSingleton<IConsumer<WebhookFanOutRetry>, WebhookFanOutRetryConsumer>();
                services.AddSingleton<IConsumer<WebhookDeliveryJob>, WebhookDeliveryJobConsumer>();
                #endregion

                (workerSetup ?? ApplicationConfigurations.ConfigureWorker)(services, CreateMessageConfiguration(secret));
            });
}
