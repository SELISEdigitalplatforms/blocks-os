namespace Localization.DomainService.Services.Import
{
    /// <summary>The error codes of the Localization key import (review, apply and worker result).</summary>
    public static class UilmImportErrorCodes
    {
        public const string FileIdRequired = "FILE_ID_REQUIRED";
        public const string FileNotFound = "FILE_NOT_FOUND";
        public const string FileDownloadFailed = "FILE_DOWNLOAD_FAILED";
        public const string FileTooLarge = "FILE_TOO_LARGE";
        public const string UnsupportedFileType = "UNSUPPORTED_FILE_TYPE";
        public const string InvalidFile = "INVALID_FILE";
        public const string MissingColumns = "MISSING_COLUMNS";
        public const string EmptyFile = "EMPTY_FILE";
        public const string TooManyKeys = "TOO_MANY_KEYS";

        public const string InvalidRequest = "INVALID_REQUEST";
        public const string ReviewNotFound = "REVIEW_NOT_FOUND";
        public const string ReviewFileMismatch = "REVIEW_FILE_MISMATCH";
        public const string ReviewAlreadyApplied = "REVIEW_ALREADY_APPLIED";
        public const string ReviewMismatch = "REVIEW_MISMATCH";
        public const string FileChanged = "FILE_CHANGED";
        public const string KeysChangedAfterReview = "KEYS_CHANGED_AFTER_REVIEW";
        public const string NothingToImport = "NOTHING_TO_IMPORT";
        /// <summary>The review passed its checks but its import could not be queued (503); the same apply can be sent again.</summary>
        public const string QueueFailed = "QUEUE_FAILED";

        public const string PartiallyApplied = "PARTIALLY_APPLIED";
        public const string ImportFailed = "IMPORT_FAILED";
        public const string AnalysisTimedOut = "ANALYSIS_TIMED_OUT";

        // XLF (spec #416 §6.1, §6.5): the preview's XLF settings, and the direct import that XLF does not have.
        public const string XlfLanguageRequired = "XLF_LANGUAGE_REQUIRED";
        public const string XlfLanguageUnknown = "XLF_LANGUAGE_UNKNOWN";
        public const string XlfModuleRequired = "XLF_MODULE_REQUIRED";
        public const string XlfModuleNotFound = "XLF_MODULE_NOT_FOUND";
        public const string XlfReviewRequired = "XLF_REVIEW_REQUIRED";

        /// <summary>The message of <see cref="XlfReviewRequired"/>.</summary>
        public const string XlfReviewRequiredMessage = "XLF files must be imported through the import review. Start with Key/UilmImportPreview.";
    }

    /// <summary>One structure problem of an import file. <see cref="Row"/> is the 1-based row (0 is the CSV/XLSX header), or null.</summary>
    public sealed class UilmImportProblem
    {
        public int? Row { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    /// <summary>A file the import refuses: <see cref="Code"/> is the error code, <see cref="StatusCode"/> its HTTP status.</summary>
    public sealed class UilmImportException : Exception
    {
        public UilmImportException(string code, int statusCode, IReadOnlyList<UilmImportProblem>? problems = null)
            : base(problems is { Count: > 0 } ? $"{code}: {string.Join(", ", problems.Select(p => p.Message))}" : code)
        {
            Code = code;
            StatusCode = statusCode;
            Problems = problems ?? Array.Empty<UilmImportProblem>();
        }

        public UilmImportException()
            : this(UilmImportErrorCodes.InvalidFile, 400)
        {
        }

        public UilmImportException(string message)
            : this(message, 400)
        {
        }

        public UilmImportException(string message, Exception innerException)
            : base(message, innerException)
        {
            Code = message;
            StatusCode = 400;
            Problems = Array.Empty<UilmImportProblem>();
        }

        public string Code { get; }
        public int StatusCode { get; }
        public IReadOnlyList<UilmImportProblem> Problems { get; }
    }
}
