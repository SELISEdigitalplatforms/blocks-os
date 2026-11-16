using Blocks.Genesis;
using Identifier.DomainService.Projects;
using MongoDB.Bson.Serialization.Attributes;

namespace Identifier.DomainService.Shared.Entities
{
    [BsonIgnoreExtraElements]
    public class TenantAsset : BaseEntity
    {
        public string TenantGroupId { get; set; }
        public List<Resource> Resources { get; set; }
    }
}
