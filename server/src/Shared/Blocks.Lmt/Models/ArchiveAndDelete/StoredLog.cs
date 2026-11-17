using MongoDB.Bson.Serialization.Attributes;

namespace Blocks.Lmt.Models.ArchiveAndDelete
{
    [BsonIgnoreExtraElements]
    public class StoredLog:StoredLogForParquet
    {
        public string TenantId { get; set; }

    }
}
