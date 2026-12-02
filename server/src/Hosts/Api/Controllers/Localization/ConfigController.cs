using Blocks.Genesis;
using Localization.DomainService.Services;
using Localization.DomainService.Services.HelperService;
using Localization.DomainService.Shared;
using Localization.DomainService.Shared.DTOs;
using Localization.DomainService.Utilities;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers.Localization
{
    /// <summary>
    /// Handles operations related to language configuration settings.
    /// </summary>
    
    [ApiController]
    [Route("[controller]/[action]")]
    public class ConfigController : ControllerBase
    {

        private readonly IWebHookService _webHookService;

        public ConfigController(
            IWebHookService webHookService)
        {
            _webHookService = webHookService;
        }

        /// <summary>
        /// Retrieves the webhook configuration for the current tenant. The secret is write-only: the response carries
        /// the mask <c>********</c> and <c>hasSecret</c>, never the stored value. Reading needs the save permission,
        /// because the URL itself can carry a token.
        /// </summary>
        [HttpGet]
        [ProtectedEndPoint($"{Constants.ServiceName}::config::savewebhook")]
        public async Task<WebhookConfigResponse?> GetWebHookForCurrentTenant()
        {
            return await _webHookService.GetWebhookAsync();
        }

        /// <summary>
        /// Retrieves the webhook configuration for the current tenant.
        /// </summary>
        /// <remarks>"Cloud" was an unclear alias for the current tenant. Use GetWebHookForCurrentTenant.</remarks>
        [HttpGet]
        [ProtectedEndPoint($"{Constants.ServiceName}::config::savewebhook")]
        [ApiExplorerSettings(IgnoreApi = true)]
        [Obsolete("Renamed to GetWebHookForCurrentTenant.")]
        public async Task<WebhookConfigResponse?> GetCloudWebHook()
        {
            return await GetWebHookForCurrentTenant();
        }
        /// <summary>
        /// Retrieves the webhook configuration for the current tenant.
        /// </summary>
        /// <remarks>Previously took a projectKey and read any tenant's webhook. It now always resolves to the caller's tenant.</remarks>
        [HttpGet]
        [ProtectedEndPoint($"{Constants.ServiceName}::config::savewebhook")]
        [ApiExplorerSettings(IgnoreApi = true)]
        public async Task<WebhookConfigResponse?> GetWebHook()
        {
            return await GetWebHookForCurrentTenant();
        }

        /// <summary>
        /// Saves the tenant's webhook. A secret that is missing, blank or the mask keeps the stored one; the request's
        /// <c>itemId</c> and dates are ignored, because a save always updates the tenant's one effective row.
        /// </summary>
        [HttpPost]
        [ProtectedEndPoint($"{Constants.ServiceName}::config::savewebhook")]
        public async Task<ApiResponse> SaveWebHook([FromBody] SaveWebhookRequest webhook)
        {
            if (webhook == null) return new ApiResponse("Webhook cannot be null.");
            return await _webHookService.SaveWebhookAsync(webhook);
        }
    }
}
