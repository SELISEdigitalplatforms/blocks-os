using Blocks.Billing;
﻿
using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Utilities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Net;

namespace Api.Controllers.Localization
{
    [ApiController]
    [Route("[controller]/[action]")]
    public class AssistantController : ControllerBase
    {
        private readonly IAssistantService _assistantService;
        private readonly IModuleManagementService _moduleManagementService;

        public AssistantController(IAssistantService assistantService, IModuleManagementService moduleManagementService)
        {
            _assistantService = assistantService;
            _moduleManagementService = moduleManagementService;
        }
        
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
}
