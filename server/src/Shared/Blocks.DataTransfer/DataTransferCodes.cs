namespace Blocks.DataTransfer;

/// <summary>
/// The shared codes. A code is a stable UPPER_SNAKE_CASE fact, never a sentence; values that explain it travel in a
/// <c>values</c> map. A feature may add its own codes in its own class but must not reuse one of these with another
/// meaning.
/// </summary>
public static class DataTransferCodes
{
    // Request errors.
    public const string FileRequired = "FILE_REQUIRED";
    public const string FileTooLarge = "FILE_TOO_LARGE";
    public const string InvalidFile = "INVALID_FILE";
    public const string WrongFormat = "WRONG_FORMAT";
    public const string UnsupportedVersion = "UNSUPPORTED_VERSION";
    public const string NoItems = "NO_ITEMS";
    public const string TooManyItems = "TOO_MANY_ITEMS";
    public const string InvalidChoices = "INVALID_CHOICES";
    public const string ExportNoItems = "EXPORT_NO_ITEMS";
    public const string ExportTooManyItems = "EXPORT_TOO_MANY_ITEMS";
    public const string ExportTooLarge = "EXPORT_TOO_LARGE";

    // Transfer job reason codes (#283), besides any code a handler throws.
    public const string QueueFailed = "QUEUE_FAILED";
    public const string HandlerMissing = "HANDLER_MISSING";
    public const string StorageFailed = "STORAGE_FAILED";
    public const string InternalError = "INTERNAL_ERROR";

    // Row reason codes.
    public const string ReferenceMissing = "REFERENCE_MISSING";
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string ChoiceNotAllowed = "CHOICE_NOT_ALLOWED";
    public const string CreateFailed = "CREATE_FAILED";
    /// <summary>An update's target changed or disappeared after the preview.</summary>
    public const string TargetChanged = "TARGET_CHANGED";
    public const string UpdateNotAllowed = "UPDATE_NOT_ALLOWED";
    public const string UpdateFailed = "UPDATE_FAILED";
    public const string SkippedByUser = "SKIPPED_BY_USER";

    // Warning codes.
    public const string SecretMissing = "SECRET_MISSING";
    public const string SecretDuplicate = "SECRET_DUPLICATE";
    public const string SecretCheckUnavailable = "SECRET_CHECK_UNAVAILABLE";
    public const string ValueMasked = "VALUE_MASKED";
    public const string ValueCleared = "VALUE_CLEARED";
    public const string LiteralCredential = "LITERAL_CREDENTIAL";
    public const string SameNameExists = "SAME_NAME_EXISTS";
    /// <summary>The item's hash differs from the one written at export: the file was edited.</summary>
    public const string ItemEdited = "ITEM_EDITED";
    public const string ValueDoesNotFit = "VALUE_DOES_NOT_FIT";
}
