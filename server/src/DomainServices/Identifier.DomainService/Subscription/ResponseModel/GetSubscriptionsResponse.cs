using Blocks.Genesis;
using Identifier.DomainService.Entities;
using Blocks.Genesis.Entities.Os;

namespace Identifier.DomainService.Subscription.ResponseModel
{
    public class GetSubscriptionsResponse : BaseResponse
    {
        public List<ResourceLimit> Subscriptions { get; set; } = [];
    }
}
