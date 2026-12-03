using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Bson;
using Blocks.Genesis;
using Storage.DomainService.Enums;
using Blocks.Genesis.Entities.Data;

namespace DomainService.Storage
{
    public class FileResponse : BaseResponse
    {
        public string Url { get; set; }

        [BsonRepresentation(BsonType.Int32)]
        public AccessModifier AccessModifier { get; set; }

        /// <summary>The default access this file grants when unshared: "Creator",
        /// "Organization", or null when it carries the pre-existing (allow-all) default.</summary>
        public string? ObjectAccessLevel { get; set; }

        [BsonId]
        public string ItemId { get; set; }
        public string[] Tags { get; set; }
        public Dictionary<string, FileMetaDataResponse> MetaData { get; set; }
        public string Name { get; set; }
        public string ParentDirectoryID { get; set; }

        /// <summary>The stored <c>DirectoryId</c> element, read only to resolve <see cref="ParentDirectoryID"/>.
        /// Internal, so it is neither public API nor serialized in responses.</summary>
        [BsonElement("DirectoryId")]
        internal string? StoredDirectoryId { get; set; }

        public string SystemName { get; set; }
        public int Type { get; set; }
        public string TypeString { get; set; }
        public DateTime CreatedDate { get; set; }
        public string CreatedBy { get; set; }
        public string Language { get; set; }
        public string TenantId { get; set; }
        public long SizeInBytes { get; set; }

        /// <summary>
        /// Verification status of the returned version. Missing/null and <see cref="Blocks.Genesis.Entities.Data.FileVerificationStatus.Unverified"/>
        /// behave exactly as before Phase 1; <see cref="Blocks.Genesis.Entities.Data.FileVerificationStatus.Quarantined"/> or
        /// <see cref="Blocks.Genesis.Entities.Data.FileVerificationStatus.Rejected"/> means <see cref="Url"/> is intentionally empty.
        /// </summary>
        public FileVerificationStatus? VerificationStatus { get; set; }

        /// <summary>UTC instant <see cref="Url"/> stops working. Null for an intentionally anonymous, non-expiring public URL, or when no URL was returned.</summary>
        public DateTime? DownloadUrlExpiresAtUtc { get; set; }

        public static bool Exists { get { return true; } }
    }

    public class FileMetaDataResponse
    {
        public string Type { get; set; }
        public string Value { get; set; }
    }
}
