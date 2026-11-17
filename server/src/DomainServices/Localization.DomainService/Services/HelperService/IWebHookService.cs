using Localization.DomainService.Shared;
using Localization.DomainService.Shared.Entities;

namespace Localization.DomainService.Services.HelperService
{
    public interface IWebHookService
    {
        Task<bool> CallWebhook(object payload);
        Task<ApiResponse> SaveWebhookAsync(BlocksWebhook webhook);
        Task<BlocksWebhook?> GetWebhookAsync();    }
}