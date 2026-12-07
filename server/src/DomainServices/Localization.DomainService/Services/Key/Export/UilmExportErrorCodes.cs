namespace Localization.DomainService.Services
{
    /// <summary>
    /// The reason codes of a refused or failed export. Request codes are returned as 400 errors; job codes are stored on
    /// the export record and sent in the notification with an English message that carries no exception text or URL.
    /// </summary>
    public static class UilmExportErrorCodes
    {
        // Request validation (400).
        public const string UnsupportedOutputType = "UNSUPPORTED_OUTPUT_TYPE";
        public const string InvalidDateRange = "INVALID_DATE_RANGE";
        public const string NoKnownLanguages = "NO_KNOWN_LANGUAGES";
        public const string TooLong = "TOO_LONG";
        public const string InvalidStatus = "INVALID_STATUS";
        public const string Required = "REQUIRED";
        public const string NotFound = "NOT_FOUND";

        // Request validation and job failures.
        public const string NoDefaultLanguage = "NO_DEFAULT_LANGUAGE";

        // Job failures.
        public const string NoTargetLanguages = "NO_TARGET_LANGUAGES";
        public const string ReferenceFileNotFound = "REFERENCE_FILE_NOT_FOUND";
        public const string ReferenceFileInvalid = "REFERENCE_FILE_INVALID";
        public const string ReferenceLanguageCollision = "REFERENCE_LANGUAGE_COLLISION";
        public const string XlsxCellTooLong = "XLSX_CELL_TOO_LONG";
        public const string UploadFailed = "UPLOAD_FAILED";
        public const string RecordFailed = "RECORD_FAILED";
        public const string QueueFailed = "QUEUE_FAILED";
        public const string ExportTimedOut = "EXPORT_TIMED_OUT";
        public const string InternalError = "INTERNAL_ERROR";

        /// <summary>The longest <c>ErrorMessage</c> stored or sent.</summary>
        public const int MaxMessageLength = 500;

        /// <summary>Excel's limit on the characters in one cell.</summary>
        public const int XlsxMaxCellLength = 32767;

        private static readonly Dictionary<string, string> Messages = new(StringComparer.Ordinal)
        {
            [NoDefaultLanguage] = "The project has no default language. Set one in Configure and export again.",
            [NoTargetLanguages] = "XLF needs at least one language besides the default language.",
            [ReferenceFileNotFound] = "The XLF reference file could not be read.",
            [ReferenceFileInvalid] = "The XLF reference file is not a valid XLIFF file.",
            [UploadFailed] = "The file could not be saved to storage. Try again.",
            [RecordFailed] = "The file was created but its history entry could not be saved. Try again.",
            [QueueFailed] = "The export could not be queued. Try again.",
            [ExportTimedOut] = "The export did not finish within 60 minutes.",
            [UnsupportedOutputType] = "This file format can't be exported. Choose JSON, XLSX, CSV or XLF.",
            [InternalError] = "The export failed unexpectedly. Try again; if it fails again, contact support with the file id.",
        };

        /// <summary>The fixed English message of <paramref name="code"/>; the internal-error text for a code without one.</summary>
        public static string MessageFor(string code) =>
            Messages.TryGetValue(code, out var message) ? message : Messages[InternalError];

        public static string CollisionMessage(string first, string second, string shortCode) =>
            Limit($"Languages {first} and {second} would both be written to messages.{shortCode}.xlf. Export them separately.");

        public static string CellTooLongMessage(string? module, string? keyName, string culture) =>
            Limit($"Key {module}/{keyName} has a {culture} value longer than Excel allows (32,767 characters). Export as CSV or JSON.");

        /// <summary>Cuts <paramref name="message"/> to <see cref="MaxMessageLength"/> characters.</summary>
        public static string Limit(string? message)
        {
            message ??= string.Empty;
            return message.Length <= MaxMessageLength ? message : message[..MaxMessageLength];
        }
    }
}
