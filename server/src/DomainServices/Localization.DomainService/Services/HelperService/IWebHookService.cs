using Localization.DomainService.Shared;
using Localization.DomainService.Shared.DTOs;

namespace Localization.DomainService.Services.HelperService
{
    public interface IWebHookService
    {
        Task<bool> CallWebhook(object payload);
        Task<ApiResponse> SaveWebhookAsync(SaveWebhookRequest request);

        /// <summary>The tenant's effective webhook with the secret masked, or <c>null</c> when none is configured.</summary>
        Task<WebhookConfigResponse?> GetWebhookAsync();
    }
}
