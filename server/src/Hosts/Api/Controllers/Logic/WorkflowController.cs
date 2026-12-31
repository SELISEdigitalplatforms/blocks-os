using Blocks.Billing;
using Microsoft.AspNetCore.Mvc;
using Blocks.Genesis;
using Workflow.DomainService.Dtos;
using Workflow.DomainService.Services;
using Workflow.DomainService.Logging;
using System.Text.Json;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Jobs;
using Blocks.DataTransfer.Mvc;
using Workflow.DomainService.Transfer;

namespace Api.Controllers.Logic
{
    /// <summary>
    /// Management API for workflows, their versions and their executions, routed as
    /// <c>/api/Workflow/{action}</c>. Every action except the webhook entry points requires a bearer
    /// token; the tenant always comes from <see cref="BlocksContext"/> and is never taken from the payload.
    /// </summary>
    [ApiController]
    [Route("[controller]/[action]")]
    [SuppressMessage("Major Code Smell", "S6960:Controllers should not have mixed responsibilities", Justification = "Splitting would change controller names, Swagger grouping and operation ids that clients rely on.")]
    public class WorkflowController : ControllerBase
    {

        private readonly IWorkflowService _workflowService;
        private readonly IWorkflowVersionService _workflowVersionService;
        private readonly IWorkflowExecutionService _workflowExecutionService;
        private readonly IExecutionLogService _executionLogService;

        /// <summary>Takes the workflow, version, execution and execution log services.</summary>
        public WorkflowController(
            IWorkflowService workflowService,
            IWorkflowVersionService workflowVersionService,
            IWorkflowExecutionService workflowExecutionService,
            IExecutionLogService executionLogService)
        {
            _workflowService = workflowService;
            _workflowVersionService = workflowVersionService;
            _workflowExecutionService = workflowExecutionService;
            _executionLogService = executionLogService;
        }

        /// <summary><c>POST</c> — the tenant's workflows, filtered and paged by the request body.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::workflow::read")]
        public async Task<IActionResult> GetAll([FromBody] WorkflowGetsRequestDto dto)
        {
            var tenantId = GetTenantId();
            var workflows = await _workflowService.GetAllAsync(tenantId, dto);
            return Ok(workflows);
        }

        /// <summary><c>GET</c> — one workflow by id, including its node graph.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-logic::workflow::read")]
        public async Task<IActionResult> Get([FromQuery] WorkflowGetRequestDto dto)
        {
            var tenantId = GetTenantId();
            var workflow = await _workflowService.GetAsync(tenantId, dto);
            return Ok(workflow);
        }

        /// <summary><c>POST</c> — creates a workflow. 201 on success.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::workflow::manage")]
        [BillingGuard(BillingOperations.WorkflowCreate)]
        public async Task<IActionResult> Create([FromBody] WorkflowCreateRequestDto dto)
        {
            var tenantId = GetTenantId();
            var result = await _workflowService.CreateAsync(tenantId, dto);
            return StatusCode(StatusCodes.Status201Created, result);
        }

        /// <summary><c>POST</c> — copies an existing workflow into a new one. 201 on success.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::workflow::manage")]
        [BillingGuard(BillingOperations.WorkflowCreate)]
        public async Task<IActionResult> Duplicate([FromBody] WorkflowDuplicateRequestDto dto)
        {
            var tenantId = GetTenantId();
            var result = await _workflowService.DuplicateAsync(tenantId, dto);
            return StatusCode(StatusCodes.Status201Created, result);
        }

        /// <summary><c>PUT</c> — rewrites a workflow's name, description and node graph.</summary>
        [HttpPut]
        [ProtectedEndPoint("blocks-logic::workflow::manage")]
        public async Task<IActionResult> Update([FromBody] WorkflowUpdateRequestDto dto)
        {
            var tenantId = GetTenantId();
            var result = await _workflowService.UpdateAsync(tenantId, dto);
            return Ok(result);
        }

        /// <summary>
        /// <c>PUT</c> — replaces the workflow's settings (the failure alert) and marks the workflow dirty, without
        /// touching its graph or publish state. Takes effect for the next failure, no republish needed.
        /// </summary>
        [HttpPut]
        [ProtectedEndPoint("blocks-logic::workflow::manage")]
        public async Task<IActionResult> UpdateSettings([FromBody] WorkflowUpdateSettingsRequestDto dto)
        {
            var tenantId = GetTenantId();
            var result = await _workflowService.UpdateSettingsAsync(tenantId, dto);
            return Ok(result);
        }

        /// <summary>
        /// <c>POST</c> — retired (story #258, D11/D28): imports go through <see cref="ImportUploadUrl"/>,
        /// <see cref="ImportPreview"/> and <see cref="ImportApply"/>. Always 400 <c>PREVIEW_REQUIRED</c>; nothing is queued.
        /// Any body is ignored. A message queued before the change is still imported by the worker's legacy consumer.
        /// </summary>
        // Retired action, always 400, changes no state: antiforgery does not apply (#304 Q1).
        [HttpPost] // nosemgrep: csharp.dotnet.security.mvc-missing-antiforgery.mvc-missing-antiforgery
        [ProtectedEndPoint("blocks-logic::workflow::manage")]
        public IActionResult Import()
        {
            return BadRequest(new BaseMutationResponse
            {
                IsSuccess = false,
                Errors = new Dictionary<string, string> { { "Code", WorkflowTransferCodes.PreviewRequired } },
            });
        }

        /// <summary>
        /// <c>POST</c> — starts a background export of the selected (<c>workflowIds</c>) or all workflows the caller may
        /// see (story #258). Signed-in users only, no named permission (Rule 12). Errors answer <c>{ code, values }</c>.
        /// </summary>
        [HttpPost]
        [Authorize]
        [DataTransferErrorFilter]
        [DataTransferRequestSizeLimit]
        public Task<IActionResult> Export([FromBody] WorkflowExportRequest? request, [FromServices] WorkflowExportService exportService, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(exportService);
            return TransferResultAsync(exportService.StartAsync(request, ct));
        }

        /// <summary>
        /// <c>POST</c> — retired: the file is uploaded to Storage (<see cref="ImportUploadUrl"/>) and read from there. Always
        /// 400 <c>PREVIEW_REQUIRED</c>; nothing is read.
        /// </summary>
        // Retired action, always 400, changes no state: antiforgery does not apply (#304 Q1).
        [HttpPost] // nosemgrep: csharp.dotnet.security.mvc-missing-antiforgery.mvc-missing-antiforgery
        [Authorize]
        [DataTransferErrorFilter]
        public IActionResult ImportRead() =>
            throw new DataTransferException(WorkflowTransferCodes.PreviewRequired, StatusCodes.Status400BadRequest);

        /// <summary><c>POST</c> — a Private upload of a workflow file in Cloud &gt; Default &gt; Workflow; 413 above the limit.</summary>
        [HttpPost]
        [Authorize]
        [DataTransferErrorFilter]
        [DataTransferRequestSizeLimit]
        public Task<IActionResult> ImportUploadUrl([FromBody] TransferUploadRequest? request, [FromServices] ITransferImportService importService, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(importService);
            return TransferResultAsync(importService.CreateUploadAsync(TransferAreas.Workflow, request, ct));
        }

        /// <summary><c>POST</c> — reads the uploaded file: one row per item, with warnings, requirements and Keep + Check fields; saves nothing.</summary>
        [HttpPost]
        [Authorize]
        [DataTransferErrorFilter]
        [DataTransferRequestSizeLimit]
        public Task<IActionResult> ImportPreview([FromBody] TransferPreviewRequest? request, [FromServices] ITransferImportService importService, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(importService);
            return TransferResultAsync(importService.PreviewAsync(TransferAreas.Workflow, request, ct));
        }

        /// <summary>
        /// <c>POST</c> — queues the import job with the user's choices: 409 when the file or a chosen workflow changed since
        /// the preview. The job checks every row again.
        /// </summary>
        [HttpPost]
        [Authorize]
        [BillingGuard(BillingOperations.WorkflowCreate)]
        [DataTransferErrorFilter]
        [DataTransferRequestSizeLimit]
        public Task<IActionResult> ImportApply([FromBody] TransferApplyRequest? request, [FromServices] ITransferImportService importService, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(importService);
            return TransferResultAsync(importService.StartApplyAsync(TransferAreas.Workflow, request, ct));
        }

        /// <summary>A transfer answer in S1's wire JSON (camelCase, nulls left out, UTC dates).</summary>
        private static async Task<IActionResult> TransferResultAsync<T>(Task<T> answer) =>
            new JsonResult(await answer.ConfigureAwait(false), DataTransferJson.Options);

        /// <summary><c>DELETE</c> — removes a workflow by id.</summary>
        [HttpDelete]
        [ProtectedEndPoint("blocks-logic::workflow::manage")]
        public async Task<IActionResult> Delete([FromQuery] WorkflowDeleteRequestDto dto)
        {
            var tenantId = GetTenantId();
            var result = await _workflowService.DeleteAsync(tenantId, dto);
            return Ok(result);
        }

        /// <summary><c>POST</c> — snapshots the working workflow as a new version row. 201 on success.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::workflow::manage")]
        public async Task<IActionResult> CreateVersion([FromBody] WorkflowVersionCreateRequestDto dto)
        {
            var tenantId = GetTenantId();
            var result = await _workflowVersionService.CreateVersionAsync(tenantId, dto);
            return StatusCode(StatusCodes.Status201Created, result);
        }

        /// <summary><c>POST</c> — edits an existing version's metadata.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::workflow::manage")]
        public async Task<IActionResult> UpdateVersion([FromBody] WorkflowVersionUpdateRequestDto dto)
        {
            var tenantId = GetTenantId();
            var result = await _workflowVersionService.UpdateVersionAsync(tenantId, dto);
            return Ok(result);
        }


        /// <summary><c>POST</c> — the version history for one workflow.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::workflow::read")]
        public async Task<IActionResult> GetVersions([FromBody] WorkflowGetVersionsRequestDto dto)
        {
            var tenantId = GetTenantId();
            var result = await _workflowVersionService.GetWorkflowVersionsAsync(tenantId, dto);
            return Ok(result);
        }

        /// <summary><c>POST</c> — the workflow graph as captured by a specific version.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::workflow::read")]
        public async Task<IActionResult> GetWorkflowByVersion([FromBody] GetWorkflowByVersionRequestDto dto)
        {
            var tenantId = GetTenantId();
            var result = await _workflowService.GetWorkflowByVersionAsync(tenantId, dto);
            return Ok(result);
        }

        /// <summary><c>POST</c> — snapshots the current graph as a new version and publishes it in one step.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::workflow::manage")]
        public async Task<IActionResult> PublishNewVersion([FromBody] WorkflowPublishNewVersionRequestDto dto)
        {
            var tenantId = GetTenantId();
            var result = await _workflowService.PublishNewVersionAsync(tenantId, dto);
            return Ok(result);
        }

        /// <summary><c>POST</c> — publishes an existing version, making it the one webhooks execute.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::workflow::manage")]
        public async Task<IActionResult> PublishVersion([FromBody] WorkflowPublishVersionRequestDto dto)
        {
            var tenantId = GetTenantId();
            var result = await _workflowService.PublishVersionAsync(tenantId, dto);
            return Ok(result);
        }

        /// <summary><c>POST</c> — takes the workflow out of service; its webhooks stop executing.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::workflow::manage")]
        public async Task<IActionResult> Unpublish([FromBody] WorkflowUnpublishRequestDto dto)
        {
            var tenantId = GetTenantId();
            var result = await _workflowService.UnpublishAsync(tenantId, dto);
            return Ok(result);
        }

        /// <summary><c>POST</c> — restores a soft-deleted workflow.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::workflow::manage")]
        public async Task<IActionResult> Restore([FromBody] WorkflowRestoreRequestDto dto)
        {
            var tenantId = GetTenantId();
            var result = await _workflowService.RestoreAsync(tenantId, dto);
            return Ok(result);
        }



        /// <summary>
        /// Data-plane entry point: runs the published workflow behind a webhook trigger.
        /// <c>POST /api/Workflow/Webhook/{tenantId}/{workflowId}/{webhookId}</c>. Anonymous at the framework
        /// level — the trigger's own <c>authType</c> decides whether a caller must be authenticated or
        /// authorized, and a failure surfaces here as 401. The body is not bound by the framework: the service
        /// reads it after the workflow and auth checks, as legacy JSON or the Standard format per the
        /// trigger's <c>requestFormat</c> (see <see cref="RunWebhookAsync"/> for the error statuses).
        /// </summary>
        [HttpPost("{tenantId}/{workflowId}/{webhookId}")]
        [RequestSizeLimit(WebhookIntakeLimits.RequestSizeLimitBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = WebhookIntakeLimits.FileRequestMaxBytes, ValueLengthLimit = (int)WebhookIntakeLimits.NonFileMaxBytes)]
        public Task<IActionResult> Webhook(string tenantId, string workflowId, string webhookId)
        {
            return RunWebhookAsync(() => _workflowExecutionService.TriggerWebhookAsync(workflowId, webhookId, tenantId, Request));
        }

        /// <summary>
        /// The <c>webhook-test</c> twin of <see cref="Webhook"/>: runs the DRAFT graph rather than the
        /// published version, for the console's test panel. Same route shape, same 401 behaviour.
        /// </summary>
        [ActionName("webhook-test")]
        [HttpPost("{tenantId}/{workflowId}/{webhookId}")]
        [RequestSizeLimit(WebhookIntakeLimits.RequestSizeLimitBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = WebhookIntakeLimits.FileRequestMaxBytes, ValueLengthLimit = (int)WebhookIntakeLimits.NonFileMaxBytes)]
        public Task<IActionResult> TestWebhook(string tenantId, string workflowId, string webhookId)
        {
            return RunWebhookAsync(() => _workflowExecutionService.TriggerTestWebhookAsync(workflowId, webhookId, tenantId, Request));
        }

        /// <summary>
        /// Header-based twin of <see cref="Webhook"/>: tenant comes from <c>x-blocks-key</c> rather than the
        /// path. <c>POST /api/Workflow/Webhook/{workflowId}/{webhookId}</c>. Anonymous at the framework
        /// level — missing or blank header is 400; trigger <c>authType</c> failures still surface as 401.
        /// </summary>
        [ActionName("Webhook")]
        [HttpPost("{workflowId}/{webhookId}")]
        [RequestSizeLimit(WebhookIntakeLimits.RequestSizeLimitBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = WebhookIntakeLimits.FileRequestMaxBytes, ValueLengthLimit = (int)WebhookIntakeLimits.NonFileMaxBytes)]
        public Task<IActionResult> WebhookByHeader(string workflowId, string webhookId)
        {
            if (!TryGetTenantIdFromBlocksKey(out var tenantId, out var error))
            {
                return Task.FromResult(error);
            }
            return RunWebhookAsync(() => _workflowExecutionService.TriggerWebhookAsync(workflowId, webhookId, tenantId, Request));
        }

        /// <summary>
        /// Header-based twin of <see cref="TestWebhook"/>: tenant comes from <c>x-blocks-key</c> rather than
        /// the path. <c>POST /api/Workflow/webhook-test/{workflowId}/{webhookId}</c>. Same 400/401 behaviour
        /// as <see cref="WebhookByHeader"/>.
        /// </summary>
        [ActionName("webhook-test")]
        [HttpPost("{workflowId}/{webhookId}")]
        [RequestSizeLimit(WebhookIntakeLimits.RequestSizeLimitBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = WebhookIntakeLimits.FileRequestMaxBytes, ValueLengthLimit = (int)WebhookIntakeLimits.NonFileMaxBytes)]
        public Task<IActionResult> TestWebhookByHeader(string workflowId, string webhookId)
        {
            if (!TryGetTenantIdFromBlocksKey(out var tenantId, out var error))
            {
                return Task.FromResult(error);
            }
            return RunWebhookAsync(() => _workflowExecutionService.TriggerTestWebhookAsync(workflowId, webhookId, tenantId, Request));
        }

        /// <summary>
        /// Shared webhook error mapping: 401 for a failed trigger auth, 400 for a legacy body that is not an object
        /// or array of objects, and the intake's own status (400/403/413/415/422/503) with its message otherwise.
        /// </summary>
        private async Task<IActionResult> RunWebhookAsync(Func<Task<WorkflowWebhookResponseDto?>> run)
        {
            try
            {
                return Ok(await run());
            }
            catch (UnauthorizedAccessException)
            {
                return StatusCode(401, new { message = "Unauthorized" });
            }
            catch (InvalidWebhookBodyException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
            catch (WebhookIntakeException ex)
            {
                return StatusCode(ex.StatusCode, new { message = ex.Message });
            }
        }

        /// <summary><c>POST</c> — executes a single node in isolation and returns its output, for the node inspector.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::workflow::manage")]
        public async Task<IActionResult> StepExecute([FromBody] StepExecuteRequestDto dto)
        {
            var tenantId = GetTenantId();
            var executions = await _workflowExecutionService.StepExecuteAsync(tenantId, dto);
            return Ok(executions);
        }

        /// <summary>
        /// <c>POST</c> — queues a test run of the saved draft that starts at the given Manual Trigger, under the
        /// caller's identity; <c>itemId</c> is the new execution's id. The run continues on the node queues.
        /// </summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::workflow::manage")]
        [SuppressMessage("Style", "IDE1006", Justification = "The method name is the route's action name (Workflow/ManualRun).")]
        public async Task<IActionResult> ManualRun([FromBody] ManualRunRequestDto dto)
        {
            var tenantId = GetTenantId();
            var response = await _workflowExecutionService.ManualRunAsync(tenantId, dto).ConfigureAwait(false);
            return Ok(response);
        }

        /// <summary><c>POST</c> — fires a listener-type trigger by hand.</summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::workflow::manage")]
        public async Task<IActionResult> TriggerListener([FromBody] TriggerListenerRequestDto dto)
        {
            var tenantId = GetTenantId();
            var executions = await _workflowService.TriggerListenerAsync(tenantId, dto);
            return Ok(executions);
        }


        /// <summary><c>GET</c> — the execution history for one workflow.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-logic::workflow::read")]
        public async Task<IActionResult> GetExecutions([FromQuery] WorkflowExecutionsGetRequestDto dto)
        {
            var tenantId = GetTenantId();
            var executions = await _workflowExecutionService.GetExecutionsByWorkflowIdAsync(tenantId, dto);
            if (executions.HttpStatus != StatusCodes.Status200OK)
            {
                return StatusCode(executions.HttpStatus, executions);
            }

            return Ok(executions);
        }

        /// <summary><c>GET</c> — one execution, including per-node results.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-logic::workflow::read")]
        public async Task<IActionResult> GetExecution([FromQuery] WorkflowExecutionGetRequestDto dto)
        {
            var tenantId = GetTenantId();
            var execution = await _workflowExecutionService.GetExecutionByIdAsync(tenantId, dto);
            return Ok(execution);
        }

        /// <summary>
        /// <c>POST</c> — continues a failed run from where it stopped. Steps that completed are not run again,
        /// and a function step does not call again the items that already succeeded. 409 when it cannot be resumed.
        /// </summary>
        [HttpPost]
        [ProtectedEndPoint("blocks-logic::workflow::manage")]
        public async Task<IActionResult> ResumeExecution([FromBody] WorkflowExecutionGetRequestDto dto)
        {
            var tenantId = GetTenantId();
            var result = await _workflowExecutionService.ResumeExecutionAsync(tenantId, dto);
            return result.IsSuccess ? Ok(result) : Conflict(result);
        }

        /// <summary><c>GET</c> — the stage log lines of one execution (stages and counts only, never data values),
        /// with whether they are available, expired or still arriving.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-logic::workflow::read")]
        public async Task<IActionResult> GetExecutionLogs([FromQuery] WorkflowExecutionLogsGetRequestDto dto)
        {
            var tenantId = GetTenantId();
            return Ok(await _executionLogService.GetAsync(tenantId, dto, HttpContext?.RequestAborted ?? default));
        }

        /// <summary><c>GET</c> — the most recent successful execution, used to prefill node inputs from real data.</summary>
        [HttpGet]
        [ProtectedEndPoint("blocks-logic::workflow::read")]
        public async Task<IActionResult> LastSuccessfullExecution([FromQuery] LastSuccessfullExecutionRequestDto dto)
        {
            var tenantId = GetTenantId();
            var execution = await _workflowExecutionService.LastSuccessfullExecutionAsync(tenantId, dto);
            return Ok(execution);
        }

        private string GetTenantId()
        {
            var context = BlocksContext.GetContext();
            if (context == null) return "";
            return context.TenantId;
        }

        private bool TryGetTenantIdFromBlocksKey(out string tenantId, out IActionResult error)
        {
            tenantId = Request.Headers["x-blocks-key"].ToString().Trim();
            if (string.IsNullOrWhiteSpace(tenantId))
            {
                error = BadRequest(new { message = "x-blocks-key header is required" });
                return false;
            }
            error = null!;
            return true;
        }
    }
}