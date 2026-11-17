using Localization.DomainService.Shared.DTOs;
using MongoDB.Bson.Serialization.Attributes;

namespace Localization.DomainService.Shared.Entities
{
    [BsonIgnoreExtraElements]
    public class BlocksLanguageManagerTimeline : BlocksBaseTimelineEntity<LanguageManagerDto, LanguageManagerDto>
    {
    }
}
