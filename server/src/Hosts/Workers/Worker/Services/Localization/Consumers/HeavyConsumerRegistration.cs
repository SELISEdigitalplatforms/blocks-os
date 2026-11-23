using Blocks.Hosting.Workers;
using Localization.DomainService.Shared.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Localization.Worker.Consumers;

public static class HeavyConsumerRegistration
{
    public static readonly string[] Kinds =
        ["GenerateUilmFiles", "TranslateAll", "UilmImport", "UilmExport", "EnvironmentDataMigration"];

    /// <summary>
    /// Registers the five heavy localization consumers behind a per-kind <see cref="HeavyJobGate"/>. Replaces the plain
    /// <c>AddSingleton&lt;IConsumer&lt;...&gt;&gt;</c> lines for these five (called by <see cref="LocalizationWorkerPart"/>).
    /// </summary>
    public static IServiceCollection AddHeavyLocalizationConsumers(this IServiceCollection services) => services
        .AddGatedConsumer<GenerateUilmFilesEvent, GenerateUilmFilesConsumer>("GenerateUilmFiles")
        .AddGatedConsumer<TranslateAllEvent, TranslateAllEventConsumer>("TranslateAll")
        .AddGatedConsumer<UilmImportEvent, UilmImportEventConsumer>("UilmImport")
        .AddGatedConsumer<UilmExportEvent, UilmExportEventConsumer>("UilmExport")
        .AddGatedConsumer<EnvironmentDataMigrationEvent, EuroLMEnvironmentDataMigrationEventConsumer>("EnvironmentDataMigration");
}
