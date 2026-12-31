using Api.Composition.Localization;
using Blocks.Billing;
using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Utilities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using System.Net;

namespace Api.Controllers.Localization
{
    [ApiController]
    [Route("[controller]/[action]")]
    public class AssistantController : ControllerBase
    {
        private readonly IAssistantService _assistantService;
        private readonly IModuleManagementService _moduleManagementService;
        private readonly ILocalizationAiSettingsService _aiSettings;
        private readonly IAuthorizationService _authorization;
        private readonly ILogger<AssistantController> _logger;

        /// <summary>The permission <c>POST Settings</c> checks in code (spec #375 §6.3).</summary>
        public const string SaveSettingsPermission = $"{Constants.ServiceName}::assistant::savesettings";

        public AssistantController(IAssistantService assistantService, IModuleManagementService moduleManagementService,
            ILocalizationAiSettingsService aiSettings, IAuthorizationService authorization, ILogger<AssistantController> logger)
        {
            _assistantService = assistantService;
            _moduleManagementService = moduleManagementService;
            _aiSettings = aiSettings;
            _authorization = authorization;
            _logger = logger;
        }

        /// <summary>
        /// The allowed AI models of localization that exist in the model catalogue, with display names (spec #375).
        /// 404 while model selection is off.
        /// </summary>
        [HttpGet]
        [Authorize]
        public async Task<IActionResult> Models()
        {
            if (!_aiSettings.SelectionEnabled)
                return EmptyStatus(StatusCodes.Status404NotFound);

            return Ok(await _aiSettings.GetModelsAsync(HttpContext.RequestAborted));
        }

        /// <summary>The caller's project AI model setting (spec #375). 404 while model selection is off.</summary>
        [HttpGet]
        [ActionName("Settings")]
        [Authorize]
        public async Task<IActionResult> GetSettings()
        {
            if (!_aiSettings.SelectionEnabled)
                return EmptyStatus(StatusCodes.Status404NotFound);

            return Ok(await _aiSettings.GetSettingsAsync(HttpContext.RequestAborted));
        }

        /// <summary>
        /// Saves the caller's project AI model; a null or blank <c>modelId</c> means the default model (spec #375). Checks,
        /// in this order: the model-selection flag (404), the <see cref="SaveSettingsPermission"/> permission (403), then the
        /// body (400), so a caller without the permission learns nothing about the allowed list. The body is read here, after
        /// those checks, and not bound by MVC: <c>[ApiController]</c> would answer a malformed bound body with 400 before
        /// the flag and the permission are checked.
        /// </summary>
        [HttpPost]
        [ActionName("Settings")]
        [Authorize]
        public async Task<IActionResult> SaveSettings()
        {
            if (!_aiSettings.SelectionEnabled)
                return EmptyStatus(StatusCodes.Status404NotFound);
            if (!await LocalizationPermissionCheck.IsPermittedAsync(_authorization, HttpContext, SaveSettingsPermission, _logger))
                return EmptyStatus(StatusCodes.Status403Forbidden);

            var (request, readable) = await ReadSaveRequestAsync();
            var (field, message) = readable ? Validate(request) : ("Request", "The request body is not valid JSON.");
            if (field != null)
                return BadRequest(new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string> { { field, message! } }
                });

            await _aiSettings.SaveAsync(request!.ModelId, HttpContext.RequestAborted);
            return Ok(new { IsSuccess = true });
        }

        /// <summary>The JSON body of <c>POST Settings</c>: null when it is empty or <c>null</c>; not readable when it is not valid.</summary>
        private async Task<(SaveLocalizationAiSettingsRequest? Request, bool Readable)> ReadSaveRequestAsync()
        {
            using var reader = new StreamReader(Request.Body);
            var body = await reader.ReadToEndAsync(HttpContext.RequestAborted);
            if (string.IsNullOrWhiteSpace(body))
                return (null, true);
            try
            {
                return (JsonSerializer.Deserialize<SaveLocalizationAiSettingsRequest>(body, _saveRequestJson), true);
            }
            catch (JsonException)
            {
                return (null, false);
            }
        }

        private static readonly JsonSerializerOptions _saveRequestJson = new(JsonSerializerDefaults.Web);

        private (string? Field, string? Message) Validate(SaveLocalizationAiSettingsRequest? request)
        {
            if (request == null)
                return ("Request", "A request body is required.");
            if (!_aiSettings.CanSave(request.ModelId))
                return (nameof(request.ModelId), "This model is not allowed.");
            return (null, null);
        }

        /// <summary>
        /// A status with an empty body. <c>NotFound()</c> and <c>StatusCode(403)</c> would get a problem-details body from
        /// <c>[ApiController]</c>.
        /// </summary>
        private static ContentResult EmptyStatus(int statusCode) => new() { StatusCode = statusCode };
        
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::assistant::getTranslationsuggestion")]
        [BillingGuard(BillingOperations.AiUse)]
        public async Task<IActionResult> GetTranslationSuggestion([FromBody] SuggestLanguageRequest request)
        {
            // Checked before any read or AI call; only the first failing field is reported.
            var (field, message) = Validate(request);
            if (field != null)
                return BadRequest(new BaseMutationResponse
                {
                    IsSuccess = false,
                    Errors = new Dictionary<string, string> { { field, message! } }
                });

            await _moduleManagementService.ApplyModuleContextAsync(request);
            var response = await _assistantService.SuggestTranslation(request);
            return StatusCode((int)HttpStatusCode.OK, new
            {
                Content = response?.Content,
                AppliedTerms = response?.AppliedTerms ?? new List<AppliedTerm>(),
                GlossaryViolations = response?.GlossaryViolations ?? new List<GlossaryViolationDto>(),
                MissingGlossaryTranslations = response?.MissingGlossaryTranslations ?? new List<MissingGlossaryTranslation>()
            });
        }

        /// <summary>
        /// The endpoint's input limits. <see cref="SuggestLanguageRequest.ElementDetailContext"/> is not checked: a longer
        /// key context is accepted and capped in the prompt.
        /// </summary>
        private static (string? Field, string? Message) Validate(SuggestLanguageRequest? request)
        {
            if (request == null)
                return ("Request", "A request body is required.");
            if (request.SourceText?.Length > SuggestLanguageRequest.MaxSourceTextLength)
                return (nameof(request.SourceText), $"SourceText must be at most {SuggestLanguageRequest.MaxSourceTextLength} characters.");
            if (request.ElementApplicationContext?.Length > SuggestLanguageRequest.MaxApplicationContextLength)
                return (nameof(request.ElementApplicationContext), $"ElementApplicationContext must be at most {SuggestLanguageRequest.MaxApplicationContextLength} characters.");
            if (request.CurrentLanguage?.Length > SuggestLanguageRequest.MaxLanguageNameLength)
                return (nameof(request.CurrentLanguage), $"CurrentLanguage must be at most {SuggestLanguageRequest.MaxLanguageNameLength} characters.");
            if (request.DestinationLanguage?.Length > SuggestLanguageRequest.MaxLanguageNameLength)
                return (nameof(request.DestinationLanguage), $"DestinationLanguage must be at most {SuggestLanguageRequest.MaxLanguageNameLength} characters.");
            if (request.GlossaryIds?.Count > SuggestLanguageRequest.MaxGlossaryIds)
                return (nameof(request.GlossaryIds), $"Provide at most {SuggestLanguageRequest.MaxGlossaryIds} glossary ids.");
            if (request.Temperature is { } temperature && !SuggestLanguageRequest.IsValidTemperature(temperature))
                return (nameof(request.Temperature), "Temperature must be between 0 and 1.");
            return (null, null);
        }
    }

    /// <summary>The body of <c>POST Assistant/Settings</c>; other properties are ignored.</summary>
    public sealed class SaveLocalizationAiSettingsRequest
    {
        public string? ModelId { get; set; }
    }
}
