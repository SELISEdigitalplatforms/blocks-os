using Identifier.DomainService.Entities;
using Blocks.Genesis.Entities.Os;

namespace Identifier.DomainService.Subscription.Services
{
    public interface ISubscriptionRepository
    {
        public Task<List<ResourceLimit>> GetSubscriptionsAsync();
    }
}
