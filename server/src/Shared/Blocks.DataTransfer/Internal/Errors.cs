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

    public static DataTransferException NoItems() => new(DataTransferCodes.NoItems, StatusCodes.Status400BadRequest);

    public static DataTransferException TooManyItems(int count, int max) => new(
        DataTransferCodes.TooManyItems,
        StatusCodes.Status400BadRequest,
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["count"] = count, ["max"] = max });

    public static DataTransferException InvalidChoices(string key) => new(
        DataTransferCodes.InvalidChoices,
        StatusCodes.Status400BadRequest,
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["key"] = key });

    public static DataTransferException ExportNoItems() => new(DataTransferCodes.ExportNoItems, StatusCodes.Status400BadRequest);

    public static DataTransferException ExportTooManyItems(int count, int max) => new(
        DataTransferCodes.ExportTooManyItems,
        StatusCodes.Status400BadRequest,
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["count"] = count, ["max"] = max });

    public static DataTransferException ExportTooLarge(long maxBytes) => new(
        DataTransferCodes.ExportTooLarge,
        StatusCodes.Status400BadRequest,
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["maxBytes"] = maxBytes });
}
