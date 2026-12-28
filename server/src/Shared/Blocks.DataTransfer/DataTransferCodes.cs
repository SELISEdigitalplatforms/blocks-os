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
    public const string InvalidChoices = "INVALID_CHOICES";
    public const string ExportNoItems = "EXPORT_NO_ITEMS";
    public const string ExportTooLarge = "EXPORT_TOO_LARGE";
    /// <summary>No such file in this project, or the caller may not download it.</summary>
    public const string FileNotFound = "FILE_NOT_FOUND";
    /// <summary>Apply: the stored file is not the one the preview read.</summary>
    public const string FileChanged = "FILE_CHANGED";
    /// <summary>Apply: an item here that a chosen update row matched changed since the preview.</summary>
    public const string ChangedAfterPreview = "CHANGED_AFTER_PREVIEW";

    /// <summary>A job belongs to a signed-in user; the token has none (client credentials).</summary>
    public const string UserRequired = "USER_REQUIRED";

    // Transfer job reason codes (#283), besides any code a handler throws.
    public const string QueueFailed = "QUEUE_FAILED";
    public const string HandlerMissing = "HANDLER_MISSING";
    public const string MigrationNeedsFullAccess = "MIGRATION_NEEDS_FULL_ACCESS";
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
    /// <summary>Two items here share the item's name key.</summary>
    public const string AmbiguousMatch = "AMBIGUOUS_MATCH";
    /// <summary>An update-only area and no item here has the item's key.</summary>
    public const string NotFoundHere = "NOT_FOUND_HERE";
    /// <summary>A built-in item: never exported or imported.</summary>
    public const string BuiltIn = "BUILT_IN";
    /// <summary>The item has no key (name or code).</summary>
    public const string InvalidItem = "INVALID_ITEM";
    /// <summary>An earlier item of the file has the same key.</summary>
    public const string DuplicateInFile = "DUPLICATE_IN_FILE";
    /// <summary>A chosen export id is not here (values: <c>ids</c>).</summary>
    public const string ItemNotFound = "ITEM_NOT_FOUND";

    // Warning codes.
    public const string SecretMissing = "SECRET_MISSING";
    /// <summary>A new item needs a secret, and the migration does not copy secrets (or the source has none).</summary>
    public const string SecretRequired = "SECRET_REQUIRED";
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
