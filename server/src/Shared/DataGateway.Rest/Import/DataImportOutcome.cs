namespace DataGateway.Rest.Import;

/// <summary>
/// One record error as the notification carries it: <see cref="Record"/> is 1-based (null when the record could not be
/// named), <see cref="Field"/> record-relative, the message without item prefix and with no value of the file in it.
/// </summary>
public sealed record DataImportError(int? Record, string? Field, string Message, string? ValidationType);

/// <summary>
/// What one import job ended with. <see cref="Errors"/> holds every record error, in record order.
/// <see cref="SkippedCount"/> counts the records of an export file left alone because their ItemId is already stored.
/// </summary>
public sealed record DataImportOutcome(bool IsSuccess, int ImportedCount, string? ErrorCode, IReadOnlyList<DataImportError> Errors, int SkippedCount = 0)
{
    public static DataImportOutcome Success(int importedCount, int skippedCount = 0) => new(true, importedCount, null, [], skippedCount);

    /// <summary>A job-level failure: no record errors (the console words it from the code).</summary>
    public static DataImportOutcome Failed(string code) => new(false, 0, code, []);

    public static DataImportOutcome Invalid(IReadOnlyList<DataImportError> errors) => new(false, 0, DataImportCodes.ValidationFailed, errors);
}
