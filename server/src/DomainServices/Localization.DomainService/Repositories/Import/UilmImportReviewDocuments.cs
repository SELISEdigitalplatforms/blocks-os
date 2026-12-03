using Localization.DomainService.Services.Import;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace Localization.DomainService.Repositories.Import
{
    /// <summary>A stored review (collection <c>UilmImportReviews</c>); removed by its TTL index at <see cref="ExpiresAt"/>.</summary>
    [BsonIgnoreExtraElements]
    internal sealed class UilmImportReviewDocument
    {
        [BsonId]
        public string ItemId { get; set; } = string.Empty;
        public string FileId { get; set; } = string.Empty;
        public string? FileName { get; set; }
        public string Format { get; set; } = string.Empty;
        public string ContentHash { get; set; } = string.Empty;
        public string ReviewFingerprint { get; set; } = string.Empty;
        public UilmImportReviewSummary Summary { get; set; } = new();
        public List<UilmImportReviewModuleDocument> Modules { get; set; } = new();
        public List<string> ImportedLanguages { get; set; } = new();
        public List<string> UnknownLanguages { get; set; } = new();
        public List<UilmImportWarningDocument> Warnings { get; set; } = new();
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public DateTime ExpiresAt { get; set; }
        public DateTime? AppliedAt { get; set; }
    }

    [BsonIgnoreExtraElements]
    internal sealed class UilmImportReviewModuleDocument
    {
        public string ModuleName { get; set; } = string.Empty;
        public string? ModuleId { get; set; }
        public bool IsNew { get; set; }
        public int NewKeys { get; set; }
        public int ChangedKeys { get; set; }
        public int UnchangedKeys { get; set; }
        public int BlockedKeys { get; set; }
    }

    [BsonIgnoreExtraElements]
    internal sealed class UilmImportWarningDocument
    {
        public string Code { get; set; } = string.Empty;
        public int Count { get; set; }
        public List<string> Samples { get; set; } = new();
    }

    /// <summary>One key row of a stored review (collection <c>UilmImportReviewKeys</c>).</summary>
    [BsonIgnoreExtraElements]
    internal sealed class UilmImportReviewKeyDocument
    {
        [BsonId]
        public ObjectId Id { get; set; }
        public string ReviewId { get; set; } = string.Empty;
        public int RowIndex { get; set; }
        public string ModuleName { get; set; } = string.Empty;
        public string? ModuleId { get; set; }
        public string KeyName { get; set; } = string.Empty;
        public string? ExistingItemId { get; set; }
        public DateTime? ExistingLastUpdateDate { get; set; }
        public string Status { get; set; } = string.Empty;
        public string? ReasonCode { get; set; }
        public List<UilmImportKeyChangeDocument> Changes { get; set; } = new();
        public DateTime ExpiresAt { get; set; }
    }

    [BsonIgnoreExtraElements]
    internal sealed class UilmImportKeyChangeDocument
    {
        public string Culture { get; set; } = string.Empty;
        public string? Current { get; set; }
        public string? Incoming { get; set; }
    }
}
