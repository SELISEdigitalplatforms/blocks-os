using Blocks.Genesis;
using Identifier.DomainService.Entities;
using Identifier.DomainService.Subscription.Services;
using MongoDB.Driver;
using Blocks.Genesis.Entities.Os;
using Blocks.DataAccess;

namespace Identifier.DomainService.Subscription.Services
{
    public class SubscriptionRepository : ISubscriptionRepository
    {
        private readonly IDbContextProvider  _dbContextProvider;

        private readonly IBlocksDataAccess _dataAccess;

        public SubscriptionRepository(IDbContextProvider dbContextProvider, IBlocksDataAccess dataAccess)
        {
            _dbContextProvider = dbContextProvider;
            _dataAccess = dataAccess;
        }

        public async Task<List<ResourceLimit>> GetSubscriptionsAsync()
        {
            var collection = _dbContextProvider.GetCollection<ResourceLimit>("ResourceLimits");
            var scope = await _dataAccess.ReadAsync(OsSchemas.ResourceLimit, FilterDefinition<ResourceLimit>.Empty, "SubscriptionRepository.GetSubscriptionsAsync");
            // Only the API lists these: View column (property) rules clear what the caller may not see.
            return scope.Granted ? scope.ForView(await scope.Apply(collection).ToListAsync()) : new List<ResourceLimit>();
        }
    }
}
