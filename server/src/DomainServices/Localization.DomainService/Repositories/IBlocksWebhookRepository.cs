using Localization.DomainService.Shared.Entities;

namespace Localization.DomainService.Repositories
{
    public interface IBlocksWebhookRepository
    {
        Task<BlocksWebhook> GetAsync();        Task SaveAsync(BlocksWebhook webhook);
    }
}