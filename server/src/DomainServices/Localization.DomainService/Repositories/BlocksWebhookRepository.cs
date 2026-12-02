using Blocks.Genesis;
using Localization.DomainService.Shared.Entities;
using MongoDB.Driver;

namespace Localization.DomainService.Repositories
{

    public class BlocksWebhookRepository : IBlocksWebhookRepository
    {
        private readonly IDbContextProvider _dbContextProvider;
        private const string _collectionName = "BlocksWebhooks";

        public BlocksWebhookRepository(IDbContextProvider dbContextProvider)
        {
            _dbContextProvider = dbContextProvider;
        }

        private IMongoCollection<BlocksWebhook> Collection() =>
            _dbContextProvider.GetDatabase(BlocksContext.GetContext()?.TenantId ?? "")
                .GetCollection<BlocksWebhook>(_collectionName);

        internal static readonly SortDefinition<BlocksWebhook> EffectiveOrder = Builders<BlocksWebhook>.Sort
            .Ascending(w => w.CreateDate)
            .Ascending(w => w.ItemId);

        public async Task<(BlocksWebhook? Effective, bool HasDuplicates)> GetEffectiveAsync()
        {
            var rows = await Collection()
                .Find(Builders<BlocksWebhook>.Filter.Empty)
                .Sort(EffectiveOrder)
                .Limit(2)
                .ToListAsync();

            return (rows.FirstOrDefault(), rows.Count > 1);
        }

        public Task InsertAsync(BlocksWebhook webhook) => Collection().InsertOneAsync(webhook);

        public Task ReplaceAsync(BlocksWebhook webhook) => Collection().ReplaceOneAsync(
            Builders<BlocksWebhook>.Filter.Eq(w => w.ItemId, webhook.ItemId),
            webhook,
            new ReplaceOptions { IsUpsert = false });
    }
}
