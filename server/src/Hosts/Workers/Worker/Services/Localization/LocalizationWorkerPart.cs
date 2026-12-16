using Api.Composition.Localization;
using Blocks.Distributed;
using Blocks.Genesis;
using Blocks.Hosting.Background;
using Blocks.Hosting.Configuration;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Workers;
using Localization.DomainService.Services;
using Localization.Transfer;
using Localization.DomainService.Services.UilmStorage;
using Localization.DomainService.Shared;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Shared.Events;
using Localization.DomainService.Shared.Utilities;
using Localization.Worker.Consumers;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Worker.Services;
using LocalizationConstants = Localization.DomainService.Utilities.Constants;

namespace Localization.Worker;

/// <summary>
/// The localization worker's share of a worker process: UILM publishing, import/export, translation, environment data
/// migration, glossary re-checks and UILM maintenance (7 queues, 9 consumers, as the old worker).
/// <c>PublishScheduleCommand</c> is handled by <see cref="UilmMaintenanceConsumer"/> from the maintenance queue; the name is
/// shared with the logic worker, and the composed worker routes it by source queue.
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

        // UILM generation, translate-all, import, export and environment data migration: at most
        // Worker:HeavyJobs:<kind>:Max of each at once in this process (design §1).
        services.AddHeavyLocalizationConsumers();
        services.AddSingleton<IConsumer<TranslateBlocksLanguageKeyEvent>, TranslateBlocksLanguageKeyEventConsumer>();
        services.AddSingleton<IConsumer<TranslateBlocksLanguageKeysEvent>, TranslateBlocksLanguageKeysEventConsumer>();
        services.AddSingleton<IConsumer<RecheckGlossaryViolationsEvent>, RecheckGlossaryViolationsEventConsumer>();
        // The PublishScheduleCommand name is shared with the logic worker: routed by source queue in the composed worker.
        services.AddSingleton<IConsumer<PublishScheduleCommand>, UilmMaintenanceConsumer>();

        // Languages and modules import and export (story #258), on this part's transfer job queue.
        services.AddTransferJobs<LocalizationWorkerPart>(areaConfiguration);
        services.AddLocalizationTransfer();
        services.AddLocalizationKeysMigration();
        services.AddGlossaryTransfer();
    }
}
