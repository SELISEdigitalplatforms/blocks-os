using Microsoft.AspNetCore.Http;

namespace Blocks.DataTransfer.Internal;

/// <summary>The <see cref="DataTransferException"/>s of the shared codes, with their status.</summary>
internal static class Errors
{
    public static DataTransferException FileRequired() => new(DataTransferCodes.FileRequired, StatusCodes.Status400BadRequest);

    public static DataTransferException FileTooLarge(long maxBytes, long? actualBytes = null)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal) { ["maxBytes"] = maxBytes };
        if (actualBytes is not null) values["actualBytes"] = actualBytes.Value;
        return new(DataTransferCodes.FileTooLarge, StatusCodes.Status413PayloadTooLarge, values);
    }

    public static DataTransferException InvalidFile(int? index = null) => new(
        DataTransferCodes.InvalidFile,
        StatusCodes.Status400BadRequest,
        index is null ? null : new Dictionary<string, object?>(StringComparer.Ordinal) { ["index"] = index.Value });

    public static DataTransferException WrongFormat(string expected, string actual) => new(
        DataTransferCodes.WrongFormat,
        StatusCodes.Status400BadRequest,
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["expected"] = expected, ["actual"] = actual });

    public static DataTransferException UnsupportedVersion(long version, int supported) => new(
        DataTransferCodes.UnsupportedVersion,
        StatusCodes.Status400BadRequest,
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["version"] = version, ["supported"] = supported });

    public static DataTransferException FileNotFound() => new(DataTransferCodes.FileNotFound, StatusCodes.Status404NotFound);

    public static DataTransferException FileChanged() => new(DataTransferCodes.FileChanged, StatusCodes.Status409Conflict);

    public static DataTransferException ChangedAfterPreview(IReadOnlyList<string> keys) => new(
        DataTransferCodes.ChangedAfterPreview,
        StatusCodes.Status409Conflict,
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["keys"] = keys });

    /// <summary>No area of that name here, or it has no import (export-only).</summary>
    public static DataTransferException HandlerMissing() => new(DataTransferCodes.HandlerMissing, StatusCodes.Status404NotFound);

    public static DataTransferException NoItems() => new(DataTransferCodes.NoItems, StatusCodes.Status400BadRequest);

    public static DataTransferException InvalidChoices(string key) => new(
        DataTransferCodes.InvalidChoices,
        StatusCodes.Status400BadRequest,
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["key"] = key });

    public static DataTransferException ExportNoItems() => new(DataTransferCodes.ExportNoItems, StatusCodes.Status400BadRequest);

    public static DataTransferException ExportTooLarge(long maxBytes) => new(
        DataTransferCodes.ExportTooLarge,
        StatusCodes.Status400BadRequest,
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["maxBytes"] = maxBytes });
}
