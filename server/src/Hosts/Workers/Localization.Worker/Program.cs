using Api.Composition.Localization;
using Blocks.Distributed;
using Blocks.Genesis;
using Blocks.Hosting.Background;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Localization.DomainService.Services;
using Localization.DomainService.Services.UilmStorage;
using Localization.DomainService.Shared;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Shared.Events;
using Localization.DomainService.Shared.Utilities;
using Localization.Worker.Consumers;
using Microsoft.Extensions.DependencyInjection.Extensions;
using LocalizationConstants = Localization.DomainService.Utilities.Constants;

namespace Localization.Worker;

/// <summary>
/// blocks-localization-worker: UILM publishing, import/export, translation, environment data migration, glossary
/// re-checks and UILM maintenance (7 queues, 9 consumers, as the old worker).
/// </summary>
public sealed class Program : IWorkerHost
{
    /// <summary>Unchanged from the old localization worker: logs and health-ping rows keep their name.</summary>
    public static string ServiceName => "blocks-localization-worker";

    public static async Task Main(string[] args)
    {
        var vaultType = ApplicationConfigurations.ResolveVaultType();
        var secret = await ApplicationConfigurations.ConfigureLogAndSecretsAsync(ServiceName, vaultType);
        // The AI credentials from the vault, read once and passed in (no lazy vault load at first use).
        var localizationSecret = await LocalizationSecret.ProcessBlocksSecret(vaultType);

        await CreateHostBuilder(args, secret, null, localizationSecret).Build().RunAsync();
    }

    public static MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        LocalizationConstants.GetMessageConfiguration(secret.MessageConnectionString);

    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup = null) =>
        CreateHostBuilder(args, secret, workerSetup, localizationSecret: null);

    /// <param name="localizationSecret">The secret read at startup; tests pass none (a fake the services never read).</param>
    public static IHostBuilder CreateHostBuilder(
        string[] args, IBlocksSecret secret, Action<IServiceCollection, MessageConfiguration>? workerSetup, ILocalizationSecret? localizationSecret) =>
        Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, builder) => builder.AddServiceSecretDocument(secret, Areas.Localization))
            .ConfigureServices(services =>
            {
                services.AddHttpClient();
                services.AddVerioSystemSettings();

                services.AddHostedService<PeriodicPingBackgroundService>();

                // The Azure OpenAI cap is shared with the Api and every other replica.
                services.AddBlocksDistributed();
                services.TryAddSingleton<IAssistantConcurrencyGate, DistributedAssistantConcurrencyGate>();
                services.AddLocalizationServices(localizationSecret ?? new LocalizationSecret());

                services.AddSingleton<IConsumer<GenerateUilmFilesEvent>, GenerateUilmFilesConsumer>();
                services.AddSingleton<IConsumer<TranslateAllEvent>, TranslateAllEventConsumer>();
                services.AddSingleton<IConsumer<TranslateBlocksLanguageKeyEvent>, TranslateBlocksLanguageKeyEventConsumer>();
                services.AddSingleton<IConsumer<TranslateBlocksLanguageKeysEvent>, TranslateBlocksLanguageKeysEventConsumer>();
                services.AddSingleton<IConsumer<UilmImportEvent>, UilmImportEventConsumer>();
                services.AddSingleton<IConsumer<UilmExportEvent>, UilmExportEventConsumer>();
                services.AddSingleton<IConsumer<EnvironmentDataMigrationEvent>, EuroLMEnvironmentDataMigrationEventConsumer>();
                services.AddSingleton<IConsumer<RecheckGlossaryViolationsEvent>, RecheckGlossaryViolationsEventConsumer>();
                services.AddSingleton<IConsumer<PublishScheduleCommand>, UilmMaintenanceConsumer>();

                (workerSetup ?? ApplicationConfigurations.ConfigureWorker)(services, CreateMessageConfiguration(secret));
            });
}
