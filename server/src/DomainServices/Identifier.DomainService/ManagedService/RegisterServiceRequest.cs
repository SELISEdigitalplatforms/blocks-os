using Identifier.DomainService.Shared.Entities;
using MongoDB.Bson.Serialization.Attributes;

namespace Identifier.DomainService.ManagedService
{
    [BsonIgnoreExtraElements]
    public class RegisterServiceRequest
    {
        public string ServiceName { get; set; }
        public string? Description { get; set; }
        public Dictionary<string, object> Metadata { get; set; } = [];
        public List<string> Tags { get; set; } = [];
        public string ServiceType { get; set; }
    }
}
