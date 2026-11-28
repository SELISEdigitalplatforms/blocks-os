namespace DataGateway.DomainService.Models.Import;

/// <summary>Body of <c>POST schema-exchange/import/preview</c>.</summary>
public class SchemaImportPreviewRequest
{
    public string FileId { get; set; } = string.Empty;
}

/// <summary>
/// The review of an import file against the project: one row per schema of the file, in file order. Read-only: the
/// apply request sends back <see cref="ContentHash"/> and each selected row's <see cref="SchemaImportPreviewRow.CurrentFingerprint"/>.
/// </summary>
public class SchemaImportPreview
{
    /// <summary><c>v2</c> or <c>legacy</c>.</summary>
    public string Format { get; set; } = string.Empty;

    /// <summary>The v2 file's content hash; null for a legacy file.</summary>
    public string? ContentHash { get; set; }

    /// <summary>The v2 file's Options names; null for a legacy file.</summary>
    public List<string>? Options { get; set; }

    public List<SchemaImportPreviewRow> Rows { get; set; } = [];
}

public class SchemaImportPreviewRow
{
    public string SchemaName { get; set; } = string.Empty;

    /// <summary>One of <see cref="SchemaImportStatus"/>.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>One of <see cref="SchemaImportReasonCode"/> for a blocked row, otherwise null.</summary>
    public string? ReasonCode { get; set; }

    /// <summary>The messages behind a blocked row (validator and cross-schema rule messages), English.</summary>
    public List<string> Reasons { get; set; } = [];

    /// <summary>Hash of the schema's current state in the project; null when the schema does not exist.</summary>
    public string? CurrentFingerprint { get; set; }

    /// <summary>Other schemas of the file this one needs (field type, Reference/NotExistsIn rule, policy lookup).</summary>
    public List<string> Requires { get; set; } = [];

    public List<SchemaImportWarning> Warnings { get; set; } = [];

    public List<SchemaImportChange> Changes { get; set; } = [];

    /// <summary>
    /// Compact canonical JSON of the schema's current compared state (schema and the in-scope policies, validations
    /// and indexes, as the fingerprint hashes them); set only for a <c>changed</c> row within the size caps.
    /// </summary>
    public string? CurrentJson { get; set; }

    /// <summary>The incoming compared state, in the same form and under the same condition as <see cref="CurrentJson"/>.</summary>
    public string? IncomingJson { get; set; }

    /// <summary>True only for a <c>changed</c> row whose compare JSON was left out by a size cap (both sides are then null).</summary>
    public bool CompareJsonOmitted { get; set; }
}

/// <summary>One difference between the project (<see cref="Mine"/>) and the file (<see cref="Incoming"/>).</summary>
public class SchemaImportChange
{
    /// <summary>The address, e.g. <c>field:email.isUniqueData</c> or <c>policy:rls:p1:Read</c>.</summary>
    public string Field { get; set; } = string.Empty;

    /// <summary>English fallback only; the console builds its own label from <see cref="Field"/>.</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary><c>added</c>, <c>removed</c> or <c>changed</c>.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The project's value (plain value or canonical JSON); null when added.</summary>
    public string? Mine { get; set; }

    /// <summary>The file's value (plain value or canonical JSON); null when removed.</summary>
    public string? Incoming { get; set; }
}

/// <summary>A unique index the import would add whose data may not allow it.</summary>
public class SchemaImportWarning
{
    public string Index { get; set; } = string.Empty;

    /// <summary><c>duplicates</c> or <c>couldNotCheck</c>.</summary>
    public string Code { get; set; } = string.Empty;
}

public static class SchemaImportStatus
{
    public const string New = "new";
    public const string Same = "same";
    public const string Changed = "changed";
    public const string Blocked = "blocked";
}

public static class SchemaImportReasonCode
{
    public const string Invalid = "invalid";
    public const string ReservedCollectionName = "reservedCollectionName";
    public const string CollectionNameConflict = "collectionNameConflict";
    public const string DuplicateInFile = "duplicateInFile";
    public const string AmbiguousMatch = "ambiguousMatch";
    public const string DependencyBlocked = "dependencyBlocked";
}

public static class SchemaImportChangeKind
{
    public const string Added = "added";
    public const string Removed = "removed";
    public const string Changed = "changed";
}

public static class SchemaImportWarningCode
{
    public const string Duplicates = "duplicates";
    public const string CouldNotCheck = "couldNotCheck";
}

/// <summary>The <c>Message</c> codes of the preview and apply endpoints.</summary>
public static class SchemaImportErrorCode
{
    public const string FileNotFound = "FILE_NOT_FOUND";
    public const string FileTooLarge = "FILE_TOO_LARGE";
    public const string InvalidFile = "INVALID_FILE";
    public const string ContentHashMismatch = "CONTENT_HASH_MISMATCH";
    public const string PreviewRequired = "PREVIEW_REQUIRED";
    public const string FileChanged = "FILE_CHANGED";
    public const string SchemaChangedAfterPreview = "SCHEMA_CHANGED_AFTER_PREVIEW";
    public const string SelectionInvalid = "SELECTION_INVALID";
    public const string DependencyNotSelected = "DEPENDENCY_NOT_SELECTED";

    /// <summary><c>Errors[].ErrorMessage</c> of a <see cref="SelectionInvalid"/> item naming no schema of the file.</summary>
    public const string SchemaNotInFile = "SCHEMA_NOT_IN_FILE";

    /// <summary><c>Errors[].ErrorMessage</c> of a <see cref="SelectionInvalid"/> item sent twice.</summary>
    public const string DuplicateItem = "DUPLICATE_ITEM";

    /// <summary><c>Errors[].ErrorMessage</c> prefix of a <see cref="SelectionInvalid"/> blocked item: <c>BLOCKED:&lt;reasonCode&gt;</c>.</summary>
    public const string BlockedPrefix = "BLOCKED:";
}
