using Blocks.Billing;
using Blocks.Genesis;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Import;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Services;
using DataGateway.Rest.Import;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Net;

namespace Api.Controllers.Data
{
    /// <summary>
    /// Controller for schema import and export operations.
    /// </summary>
    [Route("schema-exchange")]
    [ApiController]
    public class SchemaExchangeController : ControllerBase
    {
        private readonly ISchemaExportService _schemaExportService;
        private readonly ISchemaImportService _schemaImportService;

        /// <summary>
        /// Initializes a new instance of the <see cref="SchemaExchangeController"/> class.
        /// </summary>
        /// <param name="schemaExportService">The schema export service.</param>
        /// <param name="schemaImportService">The schema import service.</param>
        public SchemaExchangeController(
            ISchemaExportService schemaExportService,
            ISchemaImportService schemaImportService)
        {
            _schemaExportService = schemaExportService;
            _schemaImportService = schemaImportService;
        }

        /// <summary>
        /// Initiates an async export of all schema definitions for a project.
        /// Returns immediately with the fileId. The exported JSON file is delivered via notification using MessageCoRelationId.
        /// </summary>
        /// <param name="request">Export options: ProjectKey, MessageCoRelationId, ExportOptions (Schema | AccessPolicies | ValidationRules | All).</param>
        /// <returns>Returns Acknowledged=true and the fileId that can be used to download the exported file.</returns>
        [HttpPost("export")]
        [ProtectedEndPoint("blocks-data::schema-exchange::export-schemas")]
        [ProducesResponseType(typeof(ServiceResponse<ActionResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> ExportSchemas([FromBody] ExportSchemaRequest request)
        {
            var response = await _schemaExportService.InitiateExportAsync(request);
            return StatusCode(response.HttpStatusCode, response);
        }

        /// <summary>
        /// Initiates an async export of every record of one schema of the token's project as a JSON file, without the
        /// values of PII fields. Returns immediately with the fileId; the job's result is delivered by the
        /// <c>schema-export</c> notification (Kind <c>schema-data-export</c>) using MessageCoRelationId.
        /// </summary>
        /// <param name="request">SchemaName (a live, non-system entity) and MessageCoRelationId; a ProjectKey is ignored.</param>
        /// <param name="schemaDataExportService">The schema data export service (from the action, so the controller's
        /// constructor stays as the schema export and import use it).</param>
        /// <param name="cancellationToken">Cancelled when the caller goes away.</param>
        /// <returns>Acknowledged=true and the fileId; 400 SCHEMA_NAME_REQUIRED; 404 SCHEMA_NOT_FOUND.</returns>
        [HttpPost("export-data")]
        [ProtectedEndPoint("blocks-data::schema-exchange::export-data")]
        [ProducesResponseType(typeof(ServiceResponse<ActionResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> ExportSchemaData(
            [FromBody] ExportSchemaDataRequest request,
            [FromServices] ISchemaDataExportService schemaDataExportService,
            CancellationToken cancellationToken)
        {
            var response = await schemaDataExportService.InitiateExportAsync(request, cancellationToken);
            return StatusCode(response.HttpStatusCode, response);
        }

        /// <summary>
        /// Queues an all-or-nothing import of one JSON file of records (already uploaded to Storage) into one live schema
        /// of the token's project (spec #385 §6.1). Only the console's impersonated project session may call it; it carries
        /// no <c>ProtectedEndPoint</c> (anyone who can open the Data tab may import), so the service authenticates the
        /// caller as the gateway does. The result is delivered by the <c>data-import</c> notification using
        /// MessageCoRelationId.
        /// </summary>
        /// <remarks>The JSON body (SchemaName, FileId, MessageCoRelationId) is read by the service after the caller check,
        /// so a malformed body never answers before 401/403 (spec §6.1 check order).</remarks>
        /// <param name="dataImportService">The data import service (from the action, so the constructor stays unchanged).</param>
        /// <param name="cancellationToken">Cancelled when the caller goes away.</param>
        /// <returns>Acknowledged=true and the fileId; 400 INVALID_REQUEST; 401 AUTH_NOT_AUTHENTICATED; 403 IMPORT_NOT_ALLOWED;
        /// 404 SCHEMA_NOT_LIVE or FILE_NOT_FOUND; 413 FILE_TOO_LARGE; 429 RATE_LIMITED; 501 ATOMIC_NOT_SUPPORTED; 500 IMPORT_NOT_QUEUED.</returns>
        [HttpPost("import-data")]
        [ProducesResponseType(typeof(ServiceResponse<ActionResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ServiceResponse<ActionResponse>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ServiceResponse<ActionResponse>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ServiceResponse<ActionResponse>), StatusCodes.Status403Forbidden)]
        [ProducesResponseType(typeof(ServiceResponse<ActionResponse>), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ServiceResponse<ActionResponse>), StatusCodes.Status413PayloadTooLarge)]
        [ProducesResponseType(typeof(ServiceResponse<ActionResponse>), StatusCodes.Status429TooManyRequests)]
        [ProducesResponseType(typeof(ServiceResponse<ActionResponse>), StatusCodes.Status500InternalServerError)]
        [ProducesResponseType(typeof(ServiceResponse<ActionResponse>), StatusCodes.Status501NotImplemented)]
        public async Task<IActionResult> ImportData(
            [FromServices] IDataImportRequestService dataImportService,
            CancellationToken cancellationToken)
        {
            var response = await dataImportService.QueueAsync(HttpContext, cancellationToken);
            return StatusCode(response.HttpStatusCode, response);
        }

        /// <summary>
        /// Reviews an import file against the project without writing anything: one row per schema of the file with
        /// its status (new, same, changed, blocked), current fingerprint, required schemas, warnings and changes.
        /// </summary>
        /// <param name="request">The FileId of the uploaded export file.</param>
        /// <param name="cancellationToken">Cancelled when the caller goes away.</param>
        /// <returns>The review; 404 FILE_NOT_FOUND, 413 FILE_TOO_LARGE, 400 INVALID_FILE or CONTENT_HASH_MISMATCH.</returns>
        [HttpPost("import/preview")]
        [ProtectedEndPoint("blocks-data::schema-exchange::import-schemas")]
        [ProducesResponseType(typeof(ServiceResponse<SchemaImportPreview>), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> PreviewImport([FromBody] SchemaImportPreviewRequest request, CancellationToken cancellationToken)
        {
            var response = await _schemaImportService.PreviewImportAsync(request, cancellationToken);
            return StatusCode(response.HttpStatusCode, response);
        }

        /// <summary>
        /// Applies a reviewed import: checks the selected schemas (each with the fingerprint the preview showed) against
        /// the file and the project, then queues the import. The result is delivered via notification using MessageCoRelationId.
        /// </summary>
        /// <param name="request">FileId, ContentHash and Items from the preview, MessageCoRelationId.</param>
        /// <returns>Acknowledged=true when queued; 400 PREVIEW_REQUIRED, SELECTION_INVALID or DEPENDENCY_NOT_SELECTED;
        /// 409 FILE_CHANGED or SCHEMA_CHANGED_AFTER_PREVIEW; 404/413 as the preview.</returns>
        [HttpPost("import")]
        [BillingGuard(BillingOperations.SchemaCreate)]
        [ProtectedEndPoint("blocks-data::schema-exchange::import-schemas")]
        [ProducesResponseType(typeof(ServiceResponse<ActionResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status409Conflict)]
        [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<IActionResult> ImportSchemas([FromBody] ImportSchemaRequest request)
        {
            var response = await _schemaImportService.InitiateImportAsync(request);
            return StatusCode(response.HttpStatusCode, response);
        }
    }
}
