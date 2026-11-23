using Blocks.Hosting.Workers;
using DataGateway.DomainService.Models.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Data.Worker.Consumers.Schemas;

public static class HeavySchemaConsumerRegistration
{
    public static readonly string[] Kinds = ["SchemaImport", "SchemaExport"];

    /// <summary>
    /// Registers the schema import/export consumers behind a per-kind <see cref="HeavyJobGate"/>. Replaces the two plain
    /// <c>AddSingleton&lt;IConsumer&lt;Schema...Event&gt;&gt;</c> lines (called by <see cref="DataWorkerPart"/>).
    /// </summary>
    public static IServiceCollection AddHeavySchemaConsumers(this IServiceCollection services) => services
        .AddGatedConsumer<SchemaImportEvent, SchemaImportEventConsumer>("SchemaImport")
        .AddGatedConsumer<SchemaExportEvent, SchemaExportEventConsumer>("SchemaExport");
}
