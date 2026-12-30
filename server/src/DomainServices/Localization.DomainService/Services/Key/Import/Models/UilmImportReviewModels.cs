using Blocks.Genesis;

namespace Localization.DomainService.Services.Import
{
    /// <summary>The body of <c>POST /Key/UilmImportPreview</c>.</summary>
    public sealed class UilmImportPreviewRequest
    {
        public string? FileId { get; set; }

        /// <summary>For an <c>.xlf</c> (required): the language of the file's translations, a project language code.</summary>
        public string? XlfLanguage { get; set; }

        /// <summary>For an <c>.xlf</c>: the existing module every key goes to. Exactly one of this and <see cref="XlfNewModuleName"/>.</summary>
        public string? XlfModuleId { get; set; }

        /// <summary>For an <c>.xlf</c>: the module to create, 1 to 50 characters after trimming (an existing module of that exact name is used).</summary>
        public string? XlfNewModuleName { get; set; }
    }

    /// <summary>The body of <c>POST /Key/UilmImportReviewKeys</c>.</summary>
    public sealed class UilmImportReviewKeysRequest
    {
        public string? ReviewId { get; set; }
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = UilmImportLimits.DefaultReviewPageSize;
        /// <summary><c>new</c>, <c>changed</c>, <c>unchanged</c>, <c>blocked</c>, or null for all.</summary>
        public string? Status { get; set; }
        public string? ModuleName { get; set; }
        public string? Search { get; set; }
    }

    /// <summary>The body of <c>POST /Key/UilmImportReview</c> and <c>POST /Key/UilmImportCancelReview</c>.</summary>
    public sealed class UilmImportReviewIdRequest
    {
        public string? ReviewId { get; set; }
    }

    /// <summary>The statuses of a stored review.</summary>
    public static class UilmImportReviewStatus
    {
        public const string Analysing = "analysing";
        public const string Ready = "ready";
        public const string Failed = "failed";
    }

    /// <summary>The key statuses of a review.</summary>
    public static class UilmImportKeyStatus
    {
        public const string New = "new";
        public const string Changed = "changed";
        public const string Unchanged = "unchanged";
        public const string Blocked = "blocked";

        public static readonly IReadOnlyList<string> All = new[] { New, Changed, Unchanged, Blocked };
    }

    /// <summary>Why a row is blocked.</summary>
    public static class UilmImportReasonCodes
    {
        public const string EmptyKeyName = "emptyKeyName";
        public const string MissingModule = "missingModule";
    }

    /// <summary>The warning codes of a review.</summary>
    public static class UilmImportWarningCodes
    {
        public const string UnknownLanguages = "unknownLanguages";
        public const string DuplicateKeysInFile = "duplicateKeysInFile";
        public const string ModuleIdNotFound = "moduleIdNotFound";
    }

    public sealed class UilmImportReviewSummary
    {
        public int TotalKeys { get; set; }
        public int NewKeys { get; set; }
        public int ChangedKeys { get; set; }
        public int UnchangedKeys { get; set; }
        public int BlockedKeys { get; set; }
        public int NewModules { get; set; }
    }

    public sealed class UilmImportReviewModule
    {
        public string ModuleName { get; set; } = string.Empty;
        public string? ModuleId { get; set; }
        public bool IsNew { get; set; }
        public int NewKeys { get; set; }
        public int ChangedKeys { get; set; }
        public int UnchangedKeys { get; set; }
        public int BlockedKeys { get; set; }
    }

    public sealed class UilmImportReviewLanguages
    {
        public IReadOnlyList<string> Imported { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> Unknown { get; set; } = Array.Empty<string>();
    }

    public sealed class UilmImportWarning
    {
        public string Code { get; set; } = string.Empty;
        public int Count { get; set; }
        public IReadOnlyList<string> Samples { get; set; } = Array.Empty<string>();
    }

    /// <summary>One culture's current and incoming value of a reviewed key.</summary>
    public sealed class UilmImportKeyChange
    {
        public string Culture { get; set; } = string.Empty;
        public string? Current { get; set; }
        public string? Incoming { get; set; }
    }

    /// <summary>One key row of a review.</summary>
    public sealed class UilmImportReviewKey
    {
        public int RowIndex { get; set; }
        public string ModuleName { get; set; } = string.Empty;
        public string KeyName { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string? ReasonCode { get; set; }
        public IReadOnlyList<UilmImportKeyChange> Changes { get; set; } = Array.Empty<UilmImportKeyChange>();
    }

    /// <summary>A refused request with a sentence saying why, beside its code in <see cref="BaseMutationResponse.Errors"/>.</summary>
    public sealed class UilmImportRefusalResponse : BaseMutationResponse
    {
        public string? Message { get; set; }
    }

    /// <summary>
    /// A review: the preview's answer (<c>analysing</c>), a review's status (<c>analysing</c>, <c>ready</c> with the
    /// comparison, <c>failed</c> with <see cref="ErrorCode"/> and <see cref="Problems"/>), or a refusal in
    /// <see cref="BaseMutationResponse.Errors"/> and <see cref="Problems"/>.
    /// </summary>
    public sealed class UilmImportReviewResponse : BaseMutationResponse
    {
        public string? ReviewId { get; set; }
        public string? Status { get; set; }
        public string? FileId { get; set; }
        public DateTime? CreatedAt { get; set; }
        public string? ErrorCode { get; set; }
        public DateTime? ExpiresAt { get; set; }
        public string? FileName { get; set; }
        /// <summary><c>json</c>, <c>csv</c> or <c>xlsx</c> once ready; <c>xlf</c> for an XLF review in every status.</summary>
        public string? Format { get; set; }
        /// <summary>An XLF review's settings (spec #416 §6.2), in every status, so the console can show and reopen them.</summary>
        public string? XlfLanguage { get; set; }
        public string? XlfModuleId { get; set; }
        public string? XlfNewModuleName { get; set; }
        public string? ContentHash { get; set; }
        public string? ReviewFingerprint { get; set; }
        public UilmImportReviewSummary? Summary { get; set; }
        public IReadOnlyList<UilmImportReviewModule>? Modules { get; set; }
        public UilmImportReviewLanguages? Languages { get; set; }
        public IReadOnlyList<UilmImportWarning>? Warnings { get; set; }
        /// <summary>Structure problems of a refused file (at most 20).</summary>
        public IReadOnlyList<UilmImportProblem>? Problems { get; set; }
    }

    /// <summary>One page of a review's key rows.</summary>
    public sealed class UilmImportReviewKeysResponse : BaseMutationResponse
    {
        public long TotalCount { get; set; }
        public int Page { get; set; }
        public int PageSize { get; set; }
        public IReadOnlyList<UilmImportReviewKey> Keys { get; set; } = Array.Empty<UilmImportReviewKey>();
    }

    /// <summary>What an import did, sent with the completion notification and the completed action.</summary>
    public sealed class UilmImportResult
    {
        public int Created { get; set; }
        public int Updated { get; set; }
        public int Unchanged { get; set; }
        public int Skipped { get; set; }
        public int NewModules { get; set; }
        public IReadOnlyList<string> SkippedLanguages { get; set; } = Array.Empty<string>();
        /// <summary>Null on success; otherwise one of the <see cref="UilmImportErrorCodes"/> a job can end with.</summary>
        public string? ErrorCode { get; set; }

        public static UilmImportResult Failed(string errorCode) => new() { ErrorCode = errorCode };
    }

    /// <summary>The outcome of a mutation: the response and its HTTP status.</summary>
    public sealed class UilmImportMutationOutcome<T>
    {
        public UilmImportMutationOutcome(int statusCode, T response)
        {
            StatusCode = statusCode;
            Response = response;
        }

        public int StatusCode { get; }
        public T Response { get; }
    }
}
