using Blocks.Hosting.Workers;
using Localization.DomainService.Shared.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Localization.Worker.Consumers;

public static class HeavyConsumerRegistration
{
    public static readonly string[] Kinds =
        ["GenerateUilmFiles", "TranslateAll", "UilmImport", "UilmImportAnalysis", "UilmExport", "EnvironmentDataMigration"];

    /// <summary>
    /// Registers the six heavy localization consumers behind a per-kind <see cref="HeavyJobGate"/>. Replaces the plain
    /// <c>AddSingleton&lt;IConsumer&lt;...&gt;&gt;</c> lines for these (called by <see cref="LocalizationWorkerPart"/>). The import's
    /// background analysis has its own kind, so analyses and imports never wait for each other.
    /// </summary>
    public static IServiceCollection AddHeavyLocalizationConsumers(this IServiceCollection services) => services
        .AddGatedConsumer<GenerateUilmFilesEvent, GenerateUilmFilesConsumer>("GenerateUilmFiles")
        .AddGatedConsumer<TranslateAllEvent, TranslateAllEventConsumer>("TranslateAll")
        .AddGatedConsumer<UilmImportEvent, UilmImportEventConsumer>("UilmImport")
        .AddGatedConsumer<UilmImportAnalysisEvent, UilmImportAnalysisEventConsumer>("UilmImportAnalysis")
        .AddGatedConsumer<UilmExportEvent, UilmExportEventConsumer>("UilmExport")
        .AddGatedConsumer<EnvironmentDataMigrationEvent, EuroLMEnvironmentDataMigrationEventConsumer>("EnvironmentDataMigration");
}
