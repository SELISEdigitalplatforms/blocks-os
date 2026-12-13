using Blocks.Hosting.Workers;
using DataGateway.DomainService.Models.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Data.Worker.Consumers.Schemas;

public static class HeavySchemaConsumerRegistration
{
    public static readonly string[] Kinds = ["SchemaImport", "SchemaExport", "SchemaDataExport"];

    /// <summary>
    /// Registers the schema import/export consumers behind a per-kind <see cref="HeavyJobGate"/>. Replaces the two plain
    /// <c>AddSingleton&lt;IConsumer&lt;Schema...Event&gt;&gt;</c> lines (called by <see cref="DataWorkerPart"/>). The schema
    /// data export (#345) has a gate of its own, so it never holds a slot of the schema export or import.
    /// </summary>
    public static IServiceCollection AddHeavySchemaConsumers(this IServiceCollection services)
    {
        services.AddSingleton<SchemaDataExportUploader>();
        // The export has no record cap: its PUT may take longer than HttpClient's default 100 s.
        services.AddHttpClient(SchemaDataExportUploader.HttpClientName, client => client.Timeout = SchemaDataExportUploader.PutTimeout);
        return services
            .AddGatedConsumer<SchemaImportEvent, SchemaImportEventConsumer>("SchemaImport")
            .AddGatedConsumer<SchemaExportEvent, SchemaExportEventConsumer>("SchemaExport")
            .AddGatedConsumer<SchemaDataExportEvent, SchemaDataExportEventConsumer>("SchemaDataExport");
    }
}
