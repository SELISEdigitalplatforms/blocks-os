using Localization.DomainService.Services.Import;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace Localization.DomainService.Repositories.Import
{
    /// <summary>
    /// A stored review (collection <c>UilmImportReviews</c>); removed by its TTL index at <see cref="ExpiresAt"/>. It is
    /// created <c>analysing</c> by the preview; the analysis sets it <c>ready</c> (with the comparison) or <c>failed</c>.
    /// </summary>
    [BsonIgnoreExtraElements]
    internal sealed class UilmImportReviewDocument
    {
        [BsonId]
        public string ItemId { get; set; } = string.Empty;
        public string FileId { get; set; } = string.Empty;
        public string? FileName { get; set; }
        /// <summary><see cref="UilmImportReviewStatus"/>; null in a review stored before the background analysis, which is ready.</summary>
        [BsonIgnoreIfNull]
        public string? Status { get; set; }
        [BsonIgnoreIfNull]
        public string? ErrorCode { get; set; }
        [BsonIgnoreIfNull]
        public List<UilmImportProblem>? Problems { get; set; }
        [BsonIgnoreIfNull]
        public string? ProjectKey { get; set; }
        public string Format { get; set; } = string.Empty;
        public string ContentHash { get; set; } = string.Empty;
        public string ReviewFingerprint { get; set; } = string.Empty;
        public UilmImportReviewSummary Summary { get; set; } = new();
        public List<UilmImportReviewModuleDocument> Modules { get; set; } = new();
        public List<string> ImportedLanguages { get; set; } = new();
        public List<string> UnknownLanguages { get; set; } = new();
        public List<UilmImportWarningDocument> Warnings { get; set; } = new();
        /// <summary>Every existing module the analysis referenced (fingerprint input).</summary>
        [BsonIgnoreIfNull]
        public List<string>? ExistingModuleIds { get; set; }
        /// <summary>The modules the import creates (fingerprint input, and what the worker inserts).</summary>
        [BsonIgnoreIfNull]
        public List<UilmImportReviewNewModuleDocument>? NewModules { get; set; }
        /// <summary>An XLF review's language (spec #416 §6.2), in the project's spelling; null for other formats.</summary>
        [BsonIgnoreIfNull]
        public string? XlfLanguage { get; set; }
        /// <summary>An XLF review's existing module; null for other formats and for a new module.</summary>
        [BsonIgnoreIfNull]
        public string? XlfModuleId { get; set; }
        /// <summary>An XLF review's new module name, trimmed; null for other formats and for an existing module.</summary>
        [BsonIgnoreIfNull]
        public string? XlfNewModuleName { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        [BsonIgnoreIfNull]
        public DateTime? ReadyAt { get; set; }
        [BsonIgnoreIfNull]
        public DateTime? FailedAt { get; set; }
        public DateTime ExpiresAt { get; set; }
        public DateTime? AppliedAt { get; set; }
        /// <summary>
        /// The analysis run that owns the review now (spec F2): the last run to claim it. Its rows carry the same
        /// <see cref="UilmImportReviewKeyDocument.RunId"/>. Null on reviews stored before run claims.
        /// </summary>
        [BsonIgnoreIfNull]
        public string? AnalysisRunId { get; set; }

        /// <summary>The status, a review stored before the background analysis read as ready (A6).</summary>
        [BsonIgnore]
        public string EffectiveStatus => Status ?? UilmImportReviewStatus.Ready;

        /// <summary>True for a review the background analysis wrote: its rows carry what the worker writes.</summary>
        [BsonIgnore]
        public bool HasStoredRows => Status is not null;

        /// <summary>The XLF settings of an XLF review, or null (other formats, and every review stored before #416).</summary>
        [BsonIgnore]
        public UilmImportXlfSettings? XlfSettings => string.IsNullOrEmpty(XlfLanguage)
            ? null
            : new UilmImportXlfSettings { Language = XlfLanguage, ModuleId = XlfModuleId, NewModuleName = XlfNewModuleName };
    }

    /// <summary>A module the import creates: the id it gets and its name.</summary>
    [BsonIgnoreExtraElements]
    internal sealed class UilmImportReviewNewModuleDocument
    {
        public string ItemId { get; set; } = string.Empty;
        public string ModuleName { get; set; } = string.Empty;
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
        /// <summary>New and changed rows: the folded project-culture values the import writes.</summary>
        [BsonIgnoreIfNull]
        public List<UilmImportIncomingDocument>? Incoming { get; set; }
        [BsonIgnoreIfNull]
        public bool? IsPartiallyTranslated { get; set; }
        /// <summary>New keys: the routes the file gives.</summary>
        [BsonIgnoreIfNull]
        public List<string>? Routes { get; set; }
        /// <summary>The new module the key goes to (<see cref="ModuleId"/> is then null).</summary>
        [BsonIgnoreIfNull]
        public string? NewModuleName { get; set; }
        /// <summary>The analysis run that wrote the row; null on rows stored before run claims.</summary>
        [BsonIgnoreIfNull]
        public string? RunId { get; set; }
        public DateTime ExpiresAt { get; set; }
    }

    /// <summary>One culture value a row writes; <see cref="CharacterLength"/> only when the file gives one.</summary>
    [BsonIgnoreExtraElements]
    internal sealed class UilmImportIncomingDocument
    {
        public string Culture { get; set; } = string.Empty;
        public string? Value { get; set; }
        [BsonIgnoreIfNull]
        public int? CharacterLength { get; set; }
    }

    [BsonIgnoreExtraElements]
    internal sealed class UilmImportKeyChangeDocument
    {
        public string Culture { get; set; } = string.Empty;
        public string? Current { get; set; }
        public string? Incoming { get; set; }
    }
}
