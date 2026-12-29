using DataGateway.Rest.Errors;

namespace DataGateway.Rest.Import;

/// <summary>
/// The codes and fixed English texts of the data import (spec #385 §6.1, §6.4). Existing gateway names are reused where
/// they exist (T2). The endpoint's code is the response's <c>message</c>; the job's is the notification's <c>ErrorCode</c>.
/// </summary>
public static class DataImportCodes
{
    // ---- the endpoint ----
    public const string InvalidRequest = "INVALID_REQUEST";
    public const string NotAuthenticated = "AUTH_NOT_AUTHENTICATED";
    public const string ImportNotAllowed = "IMPORT_NOT_ALLOWED";
    public const string ImportNotQueued = "IMPORT_NOT_QUEUED";
    public const string RateLimited = GatewayProblemMapper.RateLimitedCode;

    // ---- the endpoint and the job ----
    public const string SchemaNotLive = "SCHEMA_NOT_LIVE";
    public const string FileNotFound = "FILE_NOT_FOUND";
    public const string FileTooLarge = "FILE_TOO_LARGE";
    public const string AtomicNotSupported = "ATOMIC_NOT_SUPPORTED";

    // ---- the job ----
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string InvalidFile = "INVALID_FILE";
    public const string ExportSchemaMismatch = "EXPORT_SCHEMA_MISMATCH";
    public const string ExportVersionNotSupported = "EXPORT_VERSION_NOT_SUPPORTED";
    public const string TransactionConflict = "TRANSACTION_CONFLICT";
    public const string TransactionTimeout = "TRANSACTION_TIMEOUT";
    public const string TransactionTooLarge = "TRANSACTION_TOO_LARGE";
    public const string TransactionOutcomeUnknown = "TRANSACTION_OUTCOME_UNKNOWN";
    public const string ImportFailed = "IMPORT_FAILED";

    /// <summary>The 501 answer's <c>data.message</c>, and the job's text for <see cref="AtomicNotSupported"/>.</summary>
    public const string AtomicNotSupportedMessage =
        "Importing data needs a data source with transactions (a MongoDB replica set). This project's data source has none, so nothing was imported.";

    public const string NotAnObjectMessage = "Each record must be a JSON object.";

    /// <summary>A message that would contain a value of the record is replaced by this (T5).</summary>
    public const string ValueHiddenMessage = "The value is not valid.";

    /// <summary>Added to a required field's error when the export left that field out as personal data.</summary>
    public const string OmittedPiiHint = "Exported files leave out personal data; add this field to the file.";

    /// <summary>The server's text for each job-level code (logged; the console words them from the code).</summary>
    public static string MessageFor(string code) => code switch
    {
        InvalidFile => "The file must be a JSON array of 1 to 1000 record objects, or a data export with as many.",
        ExportSchemaMismatch => "The file was exported from another schema.",
        ExportVersionNotSupported => "The export file's version is not supported.",
        FileNotFound => "The import file was not found in Storage.",
        FileTooLarge => "The import file is larger than 10 MB.",
        SchemaNotLive => "The schema is not live.",
        AtomicNotSupported => AtomicNotSupportedMessage,
        TransactionConflict => "The import kept conflicting with other writes and was not saved. Try again.",
        TransactionTimeout => "The import took longer than one transaction may last and was not saved.",
        TransactionTooLarge => "The import is too large for one transaction and was not saved. Split the file.",
        TransactionOutcomeUnknown => "The import's outcome is unknown; check the data before retrying.",
        ValidationFailed => "Some records are not valid. Nothing was imported.",
        _ => "The import failed. Nothing was imported.",
    };
}
