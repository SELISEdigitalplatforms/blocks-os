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

        /// <summary>
        /// The billing plan the creator chose for the project (a plan code), or null for the default plan. Written once with
        /// the group's asset at creation; the Worker reads it when it first tells billing about the project. Not sent to clients.
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public string? BillingPlanCode { get; set; }
    }
}
