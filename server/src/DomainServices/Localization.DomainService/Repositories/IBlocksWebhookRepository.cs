using Localization.DomainService.Shared.Entities;

namespace Localization.DomainService.Repositories
{
    public interface IBlocksWebhookRepository
    {
        /// <summary>
        /// The tenant's effective webhook row: the earliest <c>CreateDate</c>, ties broken by the smallest <c>_id</c>.
        /// One query (<c>limit 2</c>); <c>HasDuplicates</c> is true when the tenant has more than one row.
        /// </summary>
        Task<(BlocksWebhook? Effective, bool HasDuplicates)> GetEffectiveAsync();

        /// <summary>Inserts the tenant's first webhook row.</summary>
        Task InsertAsync(BlocksWebhook webhook);

        /// <summary>Replaces the row whose <c>_id</c> is <paramref name="webhook"/>'s <c>ItemId</c>; never inserts.</summary>
        Task ReplaceAsync(BlocksWebhook webhook);
    }
}
