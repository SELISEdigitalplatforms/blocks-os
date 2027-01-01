using Blocks.Billing;
using Blocks.Genesis;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Services.Import;
using Localization.DomainService.Services.UilmStorage;
using Localization.DomainService.Shared;
using Localization.DomainService.Utilities;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Localization
{
    /// <summary>
    /// API Controller for managing Key operations.
    /// </summary>
    /// 

    [ApiController]
    [Route("[controller]/[action]")]

    public class KeyController : ControllerBase
    {
        private readonly IKeyManagementService _keyManagementService;
        private readonly IValidator<TranslateBlocksLanguageKeyRequest> _translateBlocksLanguageKeyRequestValidator;
        private readonly IValidator<TranslateBlocksLanguageKeysRequest> _translateBlocksLanguageKeysRequestValidator;
        private readonly IValidator<GetKeysRequest> _getKeysRequestValidator;
        private readonly IValidator<DeleteKeysRequest> _deleteKeysRequestValidator;
        private readonly IValidator<GetKeyTimelineRequest> _getKeyTimelineRequestValidator;
        private readonly IValidator<GetLocalizationTimelineRequest> _getLocalizationTimelineRequestValidator;
        private readonly IValidator<GetTimelineByOperationIdRequest> _getTimelineByOperationIdRequestValidator;
        private readonly IUilmImportReviewService _uilmImportReviewService;


        /// <summary>
        /// Initializes a new instance of the <see cref="KeyController"/> class.
        /// </summary>
        /// <param name="keyManagementService">The service for managing keys.</param>
        /// <param name="changeControllerContext">The context for changing controller state.</param>
        /// <param name="translateBlocksLanguageKeyRequestValidator">The validator for TranslateBlocksLanguageKeyRequest.</param>
        /// <param name="translateBlocksLanguageKeysRequestValidator">The validator for TranslateBlocksLanguageKeysRequest.</param>
        /// <param name="getKeysRequestValidator">The validator for GetKeysRequest.</param>
        /// <param name="deleteKeysRequestValidator">The validator for DeleteKeysRequest.</param>
        /// <param name="uilmImportReviewService">The step-wise key import: review, review pages and the checked apply.</param>
        /// <param name="getKeyTimelineRequestValidator">The paging and sort rules of GetTimeline.</param>
        /// <param name="getLocalizationTimelineRequestValidator">The paging and sort rules of GetLocalizationTimeline.</param>
        /// <param name="getTimelineByOperationIdRequestValidator">The operation and paging rules of GetTimelineByOperationId.</param>

        public KeyController(
            IKeyManagementService keyManagementService,
            IValidator<TranslateBlocksLanguageKeyRequest> translateBlocksLanguageKeyRequestValidator,
            IValidator<TranslateBlocksLanguageKeysRequest> translateBlocksLanguageKeysRequestValidator,
            IValidator<GetKeysRequest> getKeysRequestValidator,
            IValidator<DeleteKeysRequest> deleteKeysRequestValidator,
            IUilmImportReviewService uilmImportReviewService,
            IValidator<GetKeyTimelineRequest> getKeyTimelineRequestValidator,
            IValidator<GetLocalizationTimelineRequest> getLocalizationTimelineRequestValidator,
            IValidator<GetTimelineByOperationIdRequest> getTimelineByOperationIdRequestValidator)
        {
            _getKeyTimelineRequestValidator = getKeyTimelineRequestValidator;
            _getLocalizationTimelineRequestValidator = getLocalizationTimelineRequestValidator;
            _getTimelineByOperationIdRequestValidator = getTimelineByOperationIdRequestValidator;
            _uilmImportReviewService = uilmImportReviewService;
            _keyManagementService = keyManagementService;
            _translateBlocksLanguageKeyRequestValidator = translateBlocksLanguageKeyRequestValidator;
            _translateBlocksLanguageKeysRequestValidator = translateBlocksLanguageKeysRequestValidator;
            _getKeysRequestValidator = getKeysRequestValidator;
            _deleteKeysRequestValidator = deleteKeysRequestValidator;
        }

        /// <summary>
        /// Saves a new or existing key to the system.
        /// </summary>
        /// <param name="key">The key object to be saved. With <c>expectedLastUpdateDate</c> (optional) a full save of an
        /// existing key is written only while the stored key still carries that date.</param>
        /// <returns>A <see cref="SaveKeyResponse"/> (HTTP 200) indicating the success or failure of the save operation; its
        /// <c>publishErrorCode</c> is <c>PUBLISH_NOT_QUEUED</c> when the key was saved but its publish could not be queued.
        /// 409 <c>{errors: {expectedLastUpdateDate: "KEY_CHANGED"}}</c> when the key changed or was deleted after
        /// <c>expectedLastUpdateDate</c>.</returns>

        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::save")]
        public async Task<ActionResult<SaveKeyResponse>> Save(Key key)
        {
            if (key == null) return new SaveKeyResponse("Key cannot be null.");
            var result = await _keyManagementService.SaveKeyAsync(key);
            if (result.KeyChanged) return Conflict(KeyConcurrency.ConflictResponse());
            return result;
        }

        /// <summary>
        /// Saves multiple keys to the system in a single operation.
        /// </summary>
        /// <param name="keys">The list of key objects to be saved (at most 10,000).</param>
        /// <returns>An <see cref="ApiResponse"/> (HTTP 200) indicating the success or failure of the bulk save operation;
        /// 400 <c>{errors: {Keys: "TOO_MANY_KEYS"}}</c> for more than 10,000 entries, before anything is read.</returns>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::savekeys")]
        public async Task<ActionResult<ApiResponse>> SaveKeys([FromBody] List<Key> keys)
        {
            if (keys == null || !keys.Any()) 
                return new ApiResponse("Keys list cannot be null or empty.");
            if (keys.Count > BulkKeyTarget.MaxKeys) return BadRequest(TooManyKeys("Keys"));
            return await _keyManagementService.SaveKeysAsync(keys);
        }

        private static BaseMutationResponse TooManyKeys(string field) => new()
        {
            IsSuccess = false,
            Errors = new Dictionary<string, string> { [field] = BulkKeyTarget.TooManyKeys }
        };

        /// <summary>The 400 body of a request the validator refused: the first error code of each property.</summary>
        private static BaseMutationResponse ToErrorCodeResponse(FluentValidation.Results.ValidationResult validationResult) => new()
        {
            IsSuccess = false,
            Errors = validationResult.Errors
                .GroupBy(e => e.PropertyName)
                .ToDictionary(g => g.Key, g => g.First().ErrorCode)
        };

        /// <summary>
        /// Retrieves all available keys based on applied filters.
        /// </summary>
        /// <param name="query">The query parameters containing filters for key retrieval.</param>
        /// <returns>A <see cref="GetKeysQueryResponse"/> containing the filtered list of keys; 400 for invalid paging,
        /// sort, cursor or search input; 503 when the query exceeds its time limit. The error body's
        /// <c>Errors</c> values are the error codes in <see cref="KeyListErrorCodes"/>.</returns>
        // Read-only, but intentionally POST: the query carries a complex filter body
        // (module, translation status, missing languages, date range, paging) that does not
        // fit safely in a query string. Not cacheable by design.
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::gets")]
        public async Task<ActionResult<GetKeysQueryResponse>> Gets([FromBody] GetKeysRequest query)
        {
            if (query == null) return new GetKeysQueryResponse { Keys = new List<Key>(), TotalCount = 0 };

            var validationResult = await _getKeysRequestValidator.ValidateAsync(query);
            if (!validationResult.IsValid)
            {
                return BadRequest(new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = validationResult.Errors
                        .GroupBy(e => e.PropertyName)
                        .ToDictionary(g => g.Key, g => g.First().ErrorCode)
                });
            }

            try
            {
                return await _keyManagementService.GetKeysAsync(query);
            }
            catch (KeyListException ex)
            {
                return StatusCode(ex.StatusCode, new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string> { [ex.Field] = ex.ErrorCode }
                });
            }
        }

        /// <summary>
        /// Counts duplicate keys (same module and key name) and duplicate module names for the
        /// current tenant, and reports whether the unique indexes are in place. Read-only.
        /// </summary>
        /// <returns>A <see cref="GetDuplicateSummaryResponse"/> with the counts and index state.</returns>
        [HttpGet]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::gets")]
        public async Task<GetDuplicateSummaryResponse> GetDuplicateSummary()
        {
            return await _keyManagementService.GetDuplicateSummaryAsync();
        }

        /// <summary>
        /// Creates the unique key and module-name indexes for the current tenant, each only when
        /// that collection has no duplicates. Safe to call repeatedly.
        /// </summary>
        /// <returns>An <see cref="EnforceUniquenessResponse"/> saying which indexes are in place.</returns>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::deletekeys")]
        public async Task<EnforceUniquenessResponse> EnforceUniqueness()
        {
            return await _keyManagementService.EnforceUniquenessAsync();
        }

        /// <summary>
        /// Retrieves keys by an array of key names without pagination or filtering.
        /// </summary>
        /// <param name="request">The request containing an array of key names (at most 10,000).</param>
        /// <returns>A <see cref="GetKeysByKeyNamesResponse"/> containing the matched keys and optional error; 400
        /// <c>{errors: {KeyNames: "TOO_MANY_KEYS"}}</c> for more than 10,000 names, before anything is read.</returns>
        // Read-only, but intentionally POST: the request carries a variable-length list of
        // key names in the body, which does not fit safely in a query string. Not cacheable by design.
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::getkeysbykeynames")]
        public async Task<ActionResult<GetKeysByKeyNamesResponse>> GetsByKeyNames([FromBody] GetKeysByKeyNamesRequest request)
        {
            if (request == null)
                return new GetKeysByKeyNamesResponse { ErrorMessage = "Request cannot be null." };
            // A 400, not the 200 error message: the CLI's push must stop rather than treat every key as new.
            if (request.KeyNames?.Length > BulkKeyTarget.MaxKeys) return BadRequest(TooManyKeys("KeyNames"));
            return await _keyManagementService.GetKeysByKeyNamesAsync(request);
        }

        /// <summary>
        /// Retrieves Key timeline with pagination.
        /// </summary>
        /// <param name="query">The query parameters for filtering and pagination.</param>
        /// <returns>A paginated list of <see cref="KeyTimeline"/> objects; 400 INVALID_PAGE_SIZE (outside 1–100),
        /// INVALID_PAGE_NUMBER (below 1) or INVALID_SORT_PROPERTY (not CreateDate or LastUpdateDate).</returns>
        [HttpGet]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::gettimeline")]
        public async Task<ActionResult<GetKeyTimelineQueryResponse>> GetTimeline([FromQuery] GetKeyTimelineRequest query)
        {
            if (query == null) return new GetKeyTimelineQueryResponse();

            var validationResult = await _getKeyTimelineRequestValidator.ValidateAsync(query);
            if (!validationResult.IsValid) return BadRequest(ToErrorCodeResponse(validationResult));

            return await _keyManagementService.GetKeyTimelineAsync(query);
        }

        /// <summary>
        /// Retrieves the localization-level overview timeline grouped by operation.
        /// </summary>
        /// <param name="query">The query parameters for filtering and pagination.</param>
        /// <returns>A paginated list of operation-level timeline entries; 400 INVALID_PAGE_SIZE (outside 1–100),
        /// INVALID_PAGE_NUMBER (below 1) or INVALID_SORT_PROPERTY (not CreateDate or LastUpdateDate).</returns>
        [HttpGet]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::gettimeline")]
        public async Task<ActionResult<GetLocalizationTimelineResponse>> GetLocalizationTimeline([FromQuery] GetLocalizationTimelineRequest query)
        {
            if (query == null) return new GetLocalizationTimelineResponse();

            var validationResult = await _getLocalizationTimelineRequestValidator.ValidateAsync(query);
            if (!validationResult.IsValid) return BadRequest(ToErrorCodeResponse(validationResult));

            return await _keyManagementService.GetLocalizationTimelineAsync(query);
        }

        /// <summary>
        /// Retrieves timeline entries for a specific operation by OperationId.
        /// </summary>
        /// <param name="query">The query containing the OperationId and pagination parameters.</param>
        /// <returns>A paginated list of <see cref="KeyTimeline"/> entries for the operation; 400 OPERATION_ID_REQUIRED,
        /// INVALID_PAGE_SIZE (outside 1–100) or INVALID_PAGE_NUMBER (below 1).</returns>
        [HttpGet]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::gettimeline")]
        public async Task<ActionResult<GetKeyTimelineQueryResponse>> GetTimelineByOperationId([FromQuery] GetTimelineByOperationIdRequest query)
        {
            if (query == null) return new GetKeyTimelineQueryResponse();

            var validationResult = await _getTimelineByOperationIdRequestValidator.ValidateAsync(query);
            if (!validationResult.IsValid) return BadRequest(ToErrorCodeResponse(validationResult));

            return await _keyManagementService.GetTimelineByOperationIdAsync(query);
        }

        /// <summary>
        /// Retrieves a specific key by item ID.
        /// </summary>
        /// <param name="request">The request containing the item ID of the key to retrieve.</param>
        /// <returns>A <see cref="Key"/> object if found; otherwise, null.</returns>
        [HttpGet]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::get")]
        public async Task<Key?> Get([FromQuery] GetKeyRequest request)
        {
            if (request == null) return null;

            var result = await _keyManagementService.GetAsync(request);
            return result;
        }

        /// <summary>
        /// Deletes a specific key by item ID. Never publishes. Publish the module afterwards (Key/GenerateUilmFile) to
        /// remove the key from published files.
        /// </summary>
        /// <param name="request">The request containing the item ID of the key to delete.</param>
        /// <returns>An <see cref="IActionResult"/> indicating the success or failure of the delete operation.</returns>
        [HttpDelete]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::delete")]
        public async Task<IActionResult> Delete([FromQuery] DeleteKeyRequest request)
        {
            if (request == null) return BadRequest(new BaseMutationResponse());

            if (string.IsNullOrWhiteSpace(request.ItemId))
            {
                return BadRequest(new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                    {
                        { "ItemId", "Invalid or missing ConfigurationId" }
                    }
                });
            }

            var result = await _keyManagementService.DeleteAsync(request);
            return result.IsSuccess ? Ok(result) : BadRequest(result);
        }

        /// <summary>
        /// Deletes multiple keys, named by item IDs or by a Key/Gets filter (at most 10,000). All deleted keys share
        /// the same OperationId in the timeline. Never publishes. Publish the module afterwards (Key/GenerateUilmFile)
        /// to remove the key from published files.
        /// </summary>
        /// <param name="request">The item IDs, or the filter with the excluded IDs and the expected count.</param>
        /// <returns>A <see cref="BulkKeyActionResponse"/> with <c>deletedCount</c>: 200 when every key was deleted, and
        /// 200 with <c>isSuccess: false</c> and one <c>errors</c> entry per failed id when only some were; 400 when none
        /// was. 400 TOO_MANY_KEYS, 409 KEY_SET_CHANGED or 503 QUERY_TIMEOUT under Errors["Target"] when the target
        /// can't be acted on.</returns>
        // Bulk delete requires a request body (the list of item ids). Many proxies and HTTP
        // clients drop the body of a DELETE request, so POST is accepted as the reliable verb.
        // The DELETE verb is kept for backward compatibility with existing callers.
        [HttpPost]
        [HttpDelete]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::deletekeys")]
        public async Task<IActionResult> DeleteKeys([FromBody] DeleteKeysRequest request)
        {
            if (request == null) return BadRequest(new BaseMutationResponse());

            var validationResult = await _deleteKeysRequestValidator.ValidateAsync(request);
            if (!validationResult.IsValid) return BadRequest(ToValidationResponse(validationResult));

            try
            {
                var result = await _keyManagementService.DeleteKeysAsync(request);
                // A partial delete is a 200 with isSuccess false; only a delete that removed nothing is a 400.
                return result.IsSuccess || result.DeletedCount > 0 ? Ok(result) : BadRequest(result);
            }
            catch (BulkKeyTargetException ex)
            {
                return StatusCode(ex.StatusCode, ex.ToResponse());
            }
            catch (KeyListException ex)
            {
                return StatusCode(ex.StatusCode, ToBulkTargetError(ex));
            }
        }

        private static BaseMutationResponse ToValidationResponse(FluentValidation.Results.ValidationResult validationResult) => new()
        {
            IsSuccess = false,
            // A property can fail more than one rule; the first message is reported.
            Errors = validationResult.Errors
                .GroupBy(e => e.PropertyName)
                .ToDictionary(g => g.Key, g => g.First().ErrorMessage)
        };

        private static BulkKeyActionResponse ToBulkTargetError(KeyListException ex) => new()
        {
            IsSuccess = false,
            Errors = new Dictionary<string, string> { [BulkKeyTarget.Field] = ex.ErrorCode }
        };

        /// <summary>
        /// Returns a JSON UILM file for a specified module and language.
        /// </summary>
        /// <param name="request">The request containing the project key, module, and language information.</param>
        /// <param name="uilmFileReader">Resolves the published file (spec 6.7).</param>
        /// <returns>A JSON UILM file as a string.</returns>
        [HttpGet]
        [Authorize]
        public async Task GetCloudUilmFile([FromQuery] GetUilmFileRequest request, [FromServices] IUilmFileReader uilmFileReader)
        {
            await WriteUilmFileAsync(request, uilmFileReader);
        }

        /// <summary>
        /// Returns a JSON UILM file for a specified module and language, for anonymous callers with the project key.
        /// A file published to Storage carries an <c>ETag</c>; a matching <c>If-None-Match</c> gets <c>304</c>.
        /// </summary>
        /// <param name="request">The module and language.</param>
        /// <param name="uilmFileReader">Resolves the published file (spec 6.7).</param>
        [HttpGet]
        [RootConsoleApi]
        public async Task GetUilmFile([FromQuery] GetUilmFileRequest request, [FromServices] IUilmFileReader uilmFileReader)
        {
            await WriteUilmFileAsync(request, uilmFileReader);
        }

        /// <summary>
        /// Lists the caller's published files with their public Storage URLs, for anonymous callers with the project key,
        /// so a client can download the files directly from Storage. The response carries an <c>ETag</c> and
        /// <c>Cache-Control: no-cache</c>; a matching <c>If-None-Match</c> gets <c>304</c> with an empty body.
        /// Download each <c>url</c> without credentials. An entry whose <c>url</c>, <c>hash</c>, <c>size</c> and
        /// <c>version</c> are <c>null</c> means "fall back to <c>GetUilmFile</c>" with the same module and language;
        /// do the same when a download fails. The endpoint reads MongoDB only and never returns file content.
        /// </summary>
        /// <param name="request">Optional exact <c>ModuleName</c> and <c>Language</c> filters.</param>
        /// <param name="uilmFileReader">Builds the manifest.</param>
        [HttpGet]
        public async Task GetUilmManifest([FromQuery] GetUilmManifestRequest request, [FromServices] IUilmFileReader uilmFileReader)
        {
            var result = await uilmFileReader.GetManifestAsync(request ?? new GetUilmManifestRequest(), Request.Headers.IfNoneMatch.ToString());
            await WriteUilmReadResultAsync(result);
        }

        /// <summary>Writes the response for both read endpoints (spec 6.7).</summary>
        private async Task WriteUilmFileAsync(GetUilmFileRequest request, IUilmFileReader uilmFileReader)
        {
            if (request == null)
            {
                Response.StatusCode = 400;
                return;
            }

            await WriteUilmReadResultAsync(await uilmFileReader.ReadAsync(request, Request.Headers.IfNoneMatch.ToString()));
        }

        private async Task WriteUilmReadResultAsync(UilmFileReadResult result)
        {
            switch (result.Kind)
            {
                case UilmFileReadKind.NotModified:
                    Response.StatusCode = StatusCodes.Status304NotModified;
                    SetFileCacheHeaders(result.ETag!);
                    return;
                case UilmFileReadKind.Unavailable:
                    Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    Response.Headers.RetryAfter = "30";
                    return;
                case UilmFileReadKind.File:
                    Response.ContentType = "application/json";
                    SetFileCacheHeaders(result.ETag!);
                    Response.ContentLength = result.Bytes!.Length;
                    await Response.Body.WriteAsync(result.Bytes);
                    return;
                default:
                    Response.ContentType = "application/json";
                    await Response.WriteAsync(result.Content ?? "");
                    return;
            }
        }

        private void SetFileCacheHeaders(string etag)
        {
            Response.Headers.ETag = etag;
            Response.Headers.CacheControl = "no-cache";
        }

        /// <summary>
        /// Generates a UILM file for download. Must be called before calling /key/getuilmfile.
        /// </summary>
        /// <param name="request">The request containing the parameters for UILM file generation.</param>
        /// <returns>An <see cref="IActionResult"/> indicating the success or failure of the file generation request.</returns>
        [HttpPost]
         [ProtectedEndPoint($"{Constants.ServiceName}::key::generateuilmfile")]
        public async Task<IActionResult> GenerateUilmFile([FromBody] GenerateUilmRequest request)
        {
            if (request == null) return BadRequest(new BaseMutationResponse());
            await _keyManagementService.SendGenerateUilmFilesEvent(new GenerateUilmFilesRequest() { Guid=request.Guid,ModuleId=request.ModuleId,ForceUpload=request.ForceUpload});
            return Ok(new BaseMutationResponse { IsSuccess = true });
        }

        /// <summary>
        /// Queues a UILM Storage task for the caller's tenant only: <c>uilm-maintenance</c> (backfill, content removal,
        /// retired file deletion and reconcile) or <c>uilm-restore-content</c>.
        /// </summary>
        /// <param name="request">Optional <c>{"task": ...}</c>; without a body or task, <c>uilm-maintenance</c> runs.</param>
        /// <param name="uilmMaintenanceQueue">Queues the run.</param>
        /// <returns><c>isSuccess: true</c> once the run is queued.</returns>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::runuilmmaintenance")]
        public async Task<IActionResult> RunUilmMaintenance(
            [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] RunUilmMaintenanceRequest? request,
            [FromServices] IUilmMaintenanceQueue uilmMaintenanceQueue)
        {
            await uilmMaintenanceQueue.QueueForCurrentTenantAsync(request?.Task);
            return Ok(new BaseMutationResponse { IsSuccess = true });
        }

        /// <summary>
        /// Translates all keys without values. If a module is specified, only keys from that module are translated.
        /// </summary>
        /// <param name="request">The request containing the project key and optional module filter.</param>
        /// <returns>An <see cref="IActionResult"/> indicating the success or failure of the translation request.</returns>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::translateall")]
        [BillingGuard(BillingOperations.AiUse)]
        public async Task<IActionResult> TranslateAll(TranslateAllRequest request)
        {
            if (request == null) return BadRequest(new BaseMutationResponse());

            await _keyManagementService.SendTranslateAllEvent(request);
            return Ok(new BaseMutationResponse { IsSuccess = true });
        }

        /// <summary>
        /// Translates a specific BlocksLanguageKey by sending it to the translation queue.
        /// </summary>
        /// <param name="request">The request containing key ID, project key, and translation parameters.</param>
        /// <returns>An <see cref="IActionResult"/> indicating the success or failure of the translation request.</returns>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::translatekey")]
        [BillingGuard(BillingOperations.AiUse)]
        public async Task<IActionResult> TranslateKey(TranslateBlocksLanguageKeyRequest request)
        {
            if (request == null) return BadRequest(new BaseMutationResponse());;

            var validationResult = await _translateBlocksLanguageKeyRequestValidator.ValidateAsync(request);
            if (!validationResult.IsValid)
            {
                return BadRequest(new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = validationResult.Errors.ToDictionary(e => e.PropertyName, e => e.ErrorMessage)
                });
            }

            await _keyManagementService.SendTranslateBlocksLanguageKeyEvent(request);
            return Ok(new BaseMutationResponse { IsSuccess = true });
        }

        /// <summary>
        /// Translates multiple BlocksLanguageKeys, named by key IDs or by a Key/Gets filter (at most 10,000), by sending
        /// events of at most 1,000 keys to the translation queue. All translated keys share the same OperationId in the timeline.
        /// </summary>
        /// <param name="request">The key IDs or the filter with the excluded IDs and the expected count, plus translation parameters.</param>
        /// <returns>A <see cref="BulkKeyActionResponse"/>: 400 TOO_MANY_KEYS, 409 KEY_SET_CHANGED or 503 QUERY_TIMEOUT
        /// under Errors["Target"] when the target can't be acted on. When queueing fails: 503 QUEUE_UNAVAILABLE if no
        /// batch was queued; 200 with <c>isSuccess: false</c>, <c>queuedCount</c> and PARTIALLY_QUEUED if some were
        /// (their completion is notified once, as failed).</returns>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::translatekeys")]
        [BillingGuard(BillingOperations.AiUse)]
        public async Task<IActionResult> TranslateKeys(TranslateBlocksLanguageKeysRequest request)
        {
            if (request == null) return BadRequest(new BaseMutationResponse());

            var validationResult = await _translateBlocksLanguageKeysRequestValidator.ValidateAsync(request);
            if (!validationResult.IsValid) return BadRequest(ToValidationResponse(validationResult));

            try
            {
                var result = await _keyManagementService.SendTranslateBlocksLanguageKeysEvent(request);
                if (result?.Errors != null && result.Errors.TryGetValue(BulkKeyTarget.Field, out var code) && code == BulkKeyTarget.QueueUnavailable)
                    return StatusCode(StatusCodes.Status503ServiceUnavailable, result);
                return Ok(result);
            }
            catch (BulkKeyTargetException ex)
            {
                return StatusCode(ex.StatusCode, ex.ToResponse());
            }
            catch (KeyListException ex)
            {
                return StatusCode(ex.StatusCode, ToBulkTargetError(ex));
            }
        }

        /// <summary>
        /// Imports a UILM file. Existing keys merge (a non-empty value replaces that language's value; empty values and
        /// languages absent from the file keep the stored ones; a CharacterLength the file gives counts as a change). New keys
        /// are added; removed keys are ignored. Only new and changed keys are written and get a timeline row; unchanged keys
        /// keep their LastUpdateDate. An import that succeeds and changes no key leaves one <c>UilmImport.NoChange</c>
        /// timeline row. Without <c>ReviewId</c> the file is queued as before (the CLI and the browser extension). With it, the ready
        /// review is re-checked without the file (its fingerprint recomputed against the project), and the worker writes the
        /// review's stored rows: 400 REVIEW_NOT_FOUND, REVIEW_FILE_MISMATCH, REVIEW_MISMATCH (also for a review that is not
        /// ready) or NOTHING_TO_IMPORT; 409 REVIEW_ALREADY_APPLIED or KEYS_CHANGED_AFTER_REVIEW. The result is notified with
        /// MessageCoRelationId.
        /// </summary>
        /// <param name="request">The FileId and MessageCoRelationId, plus ReviewId, ContentHash and ReviewFingerprint of a review.</param>
        /// <returns>200 when queued; 400 FILE_ID_REQUIRED for a blank FileId; 400 XLF_REVIEW_REQUIRED for an <c>.xlf</c>
        /// without ReviewId (XLF is imported through the review only).</returns>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::uilmimport")]
        public async Task<IActionResult> UilmImport([FromBody] UilmImportRequest request)
        {
            if (request == null) return BadRequest(new BaseMutationResponse());

            if (!string.IsNullOrWhiteSpace(request.ReviewId))
            {
                var outcome = await _uilmImportReviewService.ApplyAsync(request).ConfigureAwait(false);
                return StatusCode(outcome.StatusCode, outcome.Response);
            }

            if (string.IsNullOrWhiteSpace(request.FileId) || request.FileId.Trim().Length > UilmImportLimits.MaxFileIdLength)
            {
                return BadRequest(new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string> { { nameof(UilmImportRequest.FileId), UilmImportErrorCodes.FileIdRequired } }
                });
            }

            // XLF needs the review (its language and module): refused before anything is queued (spec #416 §6.5).
            var refusal = await _uilmImportReviewService.RefuseDirectImportAsync(request.FileId.Trim()).ConfigureAwait(false);
            if (refusal is not null)
            {
                return StatusCode(refusal.StatusCode, refusal.Response);
            }

            await _keyManagementService.SendUilmImportEvent(request);
            return Ok(new BaseMutationResponse { IsSuccess = true });
        }

        /// <summary>
        /// Starts the review of an uploaded key file (JSON, CSV, XLSX or XLF): checks the request and the file's metadata, replaces
        /// the caller's open reviews (analysing, ready or failed) and answers at once with the new review, <c>analysing</c>.
        /// The worker analyses the file against the project without writing any key, module or language, then sets the
        /// review <c>ready</c> (kept 60 minutes) or <c>failed</c>, and notifies the caller (<c>Kind: "review"</c>).
        /// </summary>
        /// <param name="request">The FileId of the uploaded file; for an <c>.xlf</c> also XlfLanguage and one of XlfModuleId
        /// and XlfNewModuleName (spec #416 §6.1).</param>
        /// <param name="cancellationToken">Cancelled when the caller goes away.</param>
        /// <returns>The review (<c>reviewId</c>, <c>status: "analysing"</c>, <c>fileId</c>, <c>fileName</c>); 400 FILE_ID_REQUIRED or
        /// UNSUPPORTED_FILE_TYPE; 404 FILE_NOT_FOUND; 413 FILE_TOO_LARGE; for an <c>.xlf</c> 400 XLF_LANGUAGE_REQUIRED,
        /// XLF_LANGUAGE_UNKNOWN, XLF_MODULE_REQUIRED, XLF_MODULE_NOT_FOUND or INVALID_REQUEST.</returns>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::uilmimport")]
        [ActionName("UilmImportPreview")]
        public async Task<IActionResult> UilmImportPreviewAsync([FromBody] UilmImportPreviewRequest? request, CancellationToken cancellationToken)
        {
            var outcome = await _uilmImportReviewService.PreviewAsync(request, cancellationToken).ConfigureAwait(false);
            return StatusCode(outcome.StatusCode, outcome.Response);
        }

        /// <summary>
        /// The caller's review: <c>analysing</c>; <c>ready</c> with the summary, modules, languages, warnings, hash and
        /// fingerprint; or <c>failed</c> with <c>errorCode</c> and <c>problems</c>. A review still analysing 30 minutes after
        /// it started is failed with ANALYSIS_TIMED_OUT.
        /// </summary>
        /// <param name="request">The ReviewId.</param>
        /// <param name="cancellationToken">Cancelled when the caller goes away.</param>
        /// <returns>The review; 400 INVALID_REQUEST for a blank id; 404 REVIEW_NOT_FOUND (unknown, expired, applied or another user's).</returns>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::uilmimport")]
        [ActionName("UilmImportReview")]
        public async Task<IActionResult> UilmImportReviewAsync([FromBody] UilmImportReviewIdRequest? request, CancellationToken cancellationToken)
        {
            var outcome = await _uilmImportReviewService.GetReviewAsync(request, cancellationToken).ConfigureAwait(false);
            return StatusCode(outcome.StatusCode, outcome.Response);
        }

        /// <summary>
        /// The caller's newest open review in this project (analysing, ready or failed; not applied, not expired), as
        /// <see cref="UilmImportReviewAsync"/> answers it. A failed review stays open for 60 minutes after it failed.
        /// </summary>
        /// <param name="cancellationToken">Cancelled when the caller goes away.</param>
        /// <returns>The review; 404 REVIEW_NOT_FOUND when the caller has none.</returns>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::uilmimport")]
        [ActionName("UilmImportOpenReview")]
        public async Task<IActionResult> UilmImportOpenReviewAsync(CancellationToken cancellationToken)
        {
            var outcome = await _uilmImportReviewService.GetOpenReviewAsync(cancellationToken).ConfigureAwait(false);
            return StatusCode(outcome.StatusCode, outcome.Response);
        }

        /// <summary>Cancels the caller's review: deletes it and its rows unless it is applied. A running analysis stops writing.</summary>
        /// <param name="request">The ReviewId.</param>
        /// <param name="cancellationToken">Cancelled when the caller goes away.</param>
        /// <returns>200; 400 INVALID_REQUEST for a blank id; 404 REVIEW_NOT_FOUND; 409 REVIEW_ALREADY_APPLIED.</returns>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::uilmimport")]
        [ActionName("UilmImportCancelReview")]
        public async Task<IActionResult> UilmImportCancelReviewAsync([FromBody] UilmImportReviewIdRequest? request, CancellationToken cancellationToken)
        {
            var outcome = await _uilmImportReviewService.CancelReviewAsync(request, cancellationToken).ConfigureAwait(false);
            return StatusCode(outcome.StatusCode, outcome.Response);
        }

        /// <summary>
        /// One page of a ready review's key rows, sorted by row index, filtered by status, module and a literal,
        /// case-insensitive key-name search. Shows the current and incoming value per language of each change.
        /// </summary>
        /// <param name="request">ReviewId, Page, PageSize (1–100) and the optional filters.</param>
        /// <param name="cancellationToken">Cancelled when the caller goes away.</param>
        /// <returns>The page; 400 INVALID_REQUEST (per field); 404 REVIEW_NOT_FOUND (unknown, expired, applied, not ready or another user's).</returns>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::uilmimport")]
        [ActionName("UilmImportReviewKeys")]
        public async Task<IActionResult> UilmImportReviewKeysAsync([FromBody] UilmImportReviewKeysRequest? request, CancellationToken cancellationToken)
        {
            var outcome = await _uilmImportReviewService.GetReviewKeysAsync(request, cancellationToken).ConfigureAwait(false);
            return StatusCode(outcome.StatusCode, outcome.Response);
        }

        /// <summary>
        /// Queues an export of all modules or selected ones with their keys. The request is checked first; a valid one is
        /// recorded as InProgress and answered with the file id and name the export will have.
        /// </summary>
        /// <param name="request">The format, modules, languages and date range to export.</param>
        /// <returns>200 with <c>fileId</c> and <c>fileName</c>, or 400 with error codes keyed by field.</returns>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::uilmexport")]
        public async Task<IActionResult> UilmExport([FromBody] UilmExportRequest request)
        {
            if (request == null) return BadRequest(new BaseMutationResponse());

            var result = await _keyManagementService.QueueUilmExportAsync(request);
            return result.IsSuccess ? Ok(result) : BadRequest(result);
        }

        /// <summary>
        /// Gets one export of the project by its file id, with its status (InProgress, Ready or Failed) and reason.
        /// </summary>
        /// <param name="request">The export's file id.</param>
        /// <returns>The export record, 400 when the id is missing, or 404 when the project has no such export.</returns>
        [HttpGet]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::getuilmexportedfiles")]
        public async Task<IActionResult> GetUilmExport([FromQuery] GetUilmExportRequest request)
        {
            var fileId = request?.FileId?.Trim();
            if (string.IsNullOrEmpty(fileId) || fileId.Length > GetUilmExportRequest.MaxFileIdLength)
            {
                return BadRequest(new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string> { { nameof(GetUilmExportRequest.FileId), UilmExportErrorCodes.Required } }
                });
            }

            var result = await _keyManagementService.GetUilmExportAsync(fileId);
            if (result is null)
            {
                return NotFound(new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string> { { nameof(GetUilmExportRequest.FileId), UilmExportErrorCodes.NotFound } }
                });
            }
            return Ok(result);
        }

        /// <summary>
        /// Deletes entire key collections. (Admin use only; to be removed from public API.)
        /// </summary>
        /// <param name="request">The request containing the list of collections to delete.</param>
        /// <returns>An <see cref="IActionResult"/> indicating the success or failure of the delete operation.</returns>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::deletecollections")]
        [ApiExplorerSettings(IgnoreApi = true)]
        public async Task<IActionResult> DeleteCollections([FromBody] DeleteCollectionsRequest request)
        {
            if (request == null) return BadRequest(new BaseMutationResponse());

            if (request.Collections == null || !request.Collections.Any())
            {
                return BadRequest(new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                    {
                        { "Collections", "At least one collection must be specified" }
                    }
                });
            }

            var result = await _keyManagementService.DeleteCollectionsAsync(request);
            return result.IsSuccess ? Ok(result) : BadRequest(result);
        }

        /// <summary>
        /// Gets a paginated list of exports, newest first. Only Ready exports unless <c>Statuses</c> asks for others;
        /// each row carries its effective status. Page sizes above 100 are served as 100.
        /// </summary>
        /// <param name="request">The request containing pagination parameters, filters and statuses.</param>
        /// <returns>A paginated list of exported UILM files.</returns>
        [HttpGet]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::getuilmexportedfiles")]
        public async Task<IActionResult> GetUilmExportedFiles([FromQuery] GetUilmExportedFilesRequest request)
        {
            if (request == null) return BadRequest(new BaseMutationResponse());

            if (request.PageSize <= 0 || request.PageNumber < 0)
            {
                return BadRequest(new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                    {
                        { "Pagination", "PageSize must be greater than 0 and PageNumber must be 0 or greater" }
                    }
                });
            }

            if (request.Statuses is { Count: > 0 })
            {
                var statuses = new List<string>();
                foreach (var value in request.Statuses)
                {
                    if (!UilmExportStatus.TryNormalize(value, out var status))
                    {
                        return BadRequest(new BaseMutationResponse
                        {
                            IsSuccess = false,
                            Errors = new Dictionary<string, string> { { nameof(GetUilmExportedFilesRequest.Statuses), UilmExportErrorCodes.InvalidStatus } }
                        });
                    }
                    statuses.Add(status);
                }
                request.Statuses = statuses;
            }
            // Larger pages are served at the maximum rather than refused, so existing callers keep working.
            request.PageSize = Math.Min(request.PageSize, GetUilmExportedFilesRequest.MaxPageSize);

            var result = await _keyManagementService.GetUilmExportedFilesAsync(request);
            return Ok(result);
        }

        /// <summary>
        /// Gets a paginated list of language file generation history entries.
        /// </summary>
        /// <param name="request">The request containing pagination parameters.</param>
        /// <returns>A paginated list of language file generation history entries.</returns>
        [HttpGet]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::getlanguagefilegenerationhistory")]
        public async Task<IActionResult> GetLanguageFileGenerationHistory([FromQuery] GetLanguageFileGenerationHistoryRequest request)
        {
            if (request == null) return BadRequest(new BaseMutationResponse());

            if (request.PageSize <= 0 || request.PageNumber < 0)
            {
                return BadRequest(new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                    {
                        { "Pagination", "PageSize must be greater than 0 and PageNumber must be 0 or greater" }
                    }
                });
            }

            var result = await _keyManagementService.GetLanguageFileGenerationHistoryAsync(request);
            return Ok(result);
        }

        /// <summary>
        /// Reverts keys to a previous state.
        /// </summary>
        /// <param name="request">The request containing the item ID and rollback parameters.</param>
        /// <returns>An <see cref="IActionResult"/> indicating the success or failure of the rollback operation.</returns>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::key::rollback")]
        public async Task<IActionResult> RollBack([FromBody] RollbackRequest request)
        {
            if (request == null) return BadRequest(new BaseMutationResponse());

            if (string.IsNullOrWhiteSpace(request.ItemId))
            {
                return BadRequest(new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string>
                    {
                        { "ItemId", "Invalid or missing ItemId" }
                    }
                });
            }

            var result = await _keyManagementService.RollbackAsync(request);
            return result.IsSuccess ? Ok(result) : BadRequest(result);
        }
    }
}
