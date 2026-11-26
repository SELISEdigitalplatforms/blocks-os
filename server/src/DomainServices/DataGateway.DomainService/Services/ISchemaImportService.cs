using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Import;
using DataGateway.DomainService.Models.Responses;

namespace DataGateway.DomainService.Services;

public interface ISchemaImportService
{
    /// <summary>
    /// The import review: reads the file from the caller's project and compares each schema with the project, writing
    /// nothing. Runs the unique-index duplicate checks within their time budget.
    /// </summary>
    Task<ServiceResponse<SchemaImportPreview>> PreviewImportAsync(SchemaImportPreviewRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Called by the API controller: checks the reviewed selection against the file and the project (stale, blocked,
    /// missing dependencies), publishes a SchemaImportEvent with what it checked, and returns immediately.
    /// </summary>
    Task<ServiceResponse<ActionResponse>> InitiateImportAsync(ImportSchemaRequest request);

    /// <summary>
    /// Called by the Worker consumer: deserializes the exported JSON bytes, validates the documents,
    /// and upserts schemas, access policies, and validation rules.
    /// Returns the count of schemas imported.
    /// </summary>
    Task<int> ProcessImportAsync(SchemaImportEvent importEvent, byte[] jsonBytes);

    /// <summary>
    /// Called by the Worker consumer: the reviewed import for an event with Items (per-part stale checks, diffs,
    /// replayed unique-index operations), otherwise <see cref="ProcessImportAsync"/>; then the audit record when
    /// something was written. Returns what was created, updated, unchanged, skipped and which indexes failed.
    /// </summary>
    Task<SchemaImportResult> ImportAsync(SchemaImportEvent importEvent, byte[] jsonBytes);

}
