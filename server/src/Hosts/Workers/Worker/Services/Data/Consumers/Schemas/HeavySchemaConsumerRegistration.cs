using Blocks.Hosting.Workers;
using Data.Worker.Consumers.DataImport;
using DataGateway.DomainService.Models.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Data.Worker.Consumers.Schemas;

public static class HeavySchemaConsumerRegistration
{
    public static readonly string[] Kinds = ["SchemaImport", "SchemaExport", "SchemaDataExport", "DataImport"];

    /// <summary>
    /// Registers the schema import/export consumers behind a per-kind <see cref="HeavyJobGate"/>. Replaces the two plain
    /// <c>AddSingleton&lt;IConsumer&lt;Schema...Event&gt;&gt;</c> lines (called by <see cref="DataWorkerPart"/>). The schema
    /// data export (#345) and the data import (#385) each have a gate of their own, so neither holds a slot of another kind.
    /// </summary>
    public static IServiceCollection AddHeavySchemaConsumers(this IServiceCollection services)
    {
        services.AddSingleton<SchemaDataExportUploader>();
        // The export has no record cap: its PUT may take longer than HttpClient's default 100 s.
        services.AddHttpClient(SchemaDataExportUploader.HttpClientName, client => client.Timeout = SchemaDataExportUploader.PutTimeout);
        return services
            .AddGatedConsumer<SchemaImportEvent, SchemaImportEventConsumer>("SchemaImport")
            .AddGatedConsumer<SchemaExportEvent, SchemaExportEventConsumer>("SchemaExport")
            .AddGatedConsumer<SchemaDataExportEvent, SchemaDataExportEventConsumer>("SchemaDataExport")
            .AddGatedConsumer<DataImportEvent, DataImportEventConsumer>("DataImport");
    }
}
