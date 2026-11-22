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
/// The localization worker's share of a worker process: UILM publishing, import/export, translation, environment data
/// migration, glossary re-checks and UILM maintenance (7 queues, 9 consumers, as the old worker).
/// <c>PublishScheduleCommand</c> is handled by <see cref="UilmMaintenanceConsumer"/>; the host that wants it routed adds
/// <c>IConsumer&lt;PublishScheduleCommand&gt;</c> itself (the type is shared with the logic worker).
/// </summary>
public sealed class LocalizationWorkerPart : IWorkerPart
{
    private readonly ILocalizationSecret? _localizationSecret;

    /// <param name="localizationSecret">The secret read at startup; tests pass none (a fake the services never read).</param>
    public LocalizationWorkerPart(ILocalizationSecret? localizationSecret = null)
    {
        _localizationSecret = localizationSecret;
    }

    public string Module => "localization";

    public string Area => Areas.Localization;

    public MessageConfiguration CreateMessageConfiguration(IBlocksSecret secret) =>
        LocalizationConstants.GetMessageConfiguration(secret.MessageConnectionString);

    /// <summary>
    /// The migration completion queue: this part only publishes completion events and binds the queue to the exchange
    /// (<c>DeclareExchangeOnly</c>); the os worker consumes it.
    /// </summary>
    public IReadOnlySet<string> DeclareOnlyQueues { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        LocalizationConstants.MigrationCompletionTopicQueue,
    };

    public void AddServices(IServiceCollection services, IConfiguration areaConfiguration, IBlocksSecret secret)
    {
        services.AddHttpClient();
        services.AddVerioSystemSettings();

        services.AddHostedService<PeriodicPingBackgroundService>();

        // The Azure OpenAI cap is shared with the Api and every other replica.
        services.AddBlocksDistributed();
        services.TryAddSingleton<IAssistantConcurrencyGate, DistributedAssistantConcurrencyGate>();
        services.AddLocalizationServices(_localizationSecret ?? new LocalizationSecret());

        services.AddSingleton<IConsumer<GenerateUilmFilesEvent>, GenerateUilmFilesConsumer>();
        services.AddSingleton<IConsumer<TranslateAllEvent>, TranslateAllEventConsumer>();
        services.AddSingleton<IConsumer<TranslateBlocksLanguageKeyEvent>, TranslateBlocksLanguageKeyEventConsumer>();
        services.AddSingleton<IConsumer<TranslateBlocksLanguageKeysEvent>, TranslateBlocksLanguageKeysEventConsumer>();
        services.AddSingleton<IConsumer<UilmImportEvent>, UilmImportEventConsumer>();
        services.AddSingleton<IConsumer<UilmExportEvent>, UilmExportEventConsumer>();
        services.AddSingleton<IConsumer<EnvironmentDataMigrationEvent>, EuroLMEnvironmentDataMigrationEventConsumer>();
        services.AddSingleton<IConsumer<RecheckGlossaryViolationsEvent>, RecheckGlossaryViolationsEventConsumer>();
        // PublishScheduleCommand is shared with the logic worker: the host adds IConsumer<PublishScheduleCommand> for this handler.
        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<UilmMaintenanceConsumer>(sp));
    }
}
