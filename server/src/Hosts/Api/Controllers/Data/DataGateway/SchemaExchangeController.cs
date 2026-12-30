using Blocks.Billing;
using Blocks.Genesis;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Import;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Services;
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
