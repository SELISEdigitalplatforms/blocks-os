using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Responses;

namespace DataGateway.DomainService.Services;

/// <summary>The schema data export (spec #345): every record of one schema as a JSON file, without PII values.</summary>
public interface ISchemaDataExportService
{
    /// <summary>
    /// Called by the API controller: checks the name against the token project's live published version (without
    /// reading its data), queues a <see cref="SchemaDataExportEvent"/> and returns the new file id. 400
    /// <c>SCHEMA_NAME_REQUIRED</c> or 404 <c>SCHEMA_NOT_FOUND</c> queue nothing.
    /// </summary>
    Task<ServiceResponse<ActionResponse>> InitiateExportAsync(ExportSchemaDataRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Called by the worker consumer: reads the schema's records with one cursor and writes the export file to a temp
    /// file. Throws when the schema is no longer a live entity or the read fails; its temp files are then gone. The
    /// caller disposes the returned file, which deletes it.
    /// </summary>
    Task<SchemaDataExportFile> BuildExportFileAsync(SchemaDataExportEvent exportEvent, CancellationToken cancellationToken = default);

    /// <summary>Writes one <c>ObjectAuditLogs</c> row (Action <c>schema-data-export</c>) after a successful upload.</summary>
    Task InsertExportRecordAsync(SchemaDataExportEvent exportEvent, SchemaDataExportFile file);
}
