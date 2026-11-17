using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Repositories;
using MongoDB.Bson.Serialization.Attributes;

namespace Localization.DomainService.Services
{
    [BsonIgnoreExtraElements]
    public class KeyTimeline : BlocksBaseTimelineEntity<BlocksLanguageKey, BlocksLanguageKey>
    {
        public string? UserName { get; set; }
        public string? OperationId { get; set; }
    }
}
