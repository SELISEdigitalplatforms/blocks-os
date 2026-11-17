using Localization.DomainService.Repositories;
using MongoDB.Bson.Serialization.Attributes;

namespace Localization.DomainService.Shared.DTOs
{
    [BsonIgnoreExtraElements]
    public class LanguageManagerDto
    {
        public BlocksLanguageKey UilmResourceKey { get; set; }
        public BlocksLanguageModule UilmApplication { get; set; }
    }
}
