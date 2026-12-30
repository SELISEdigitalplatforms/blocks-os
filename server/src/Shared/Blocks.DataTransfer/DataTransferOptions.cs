namespace Blocks.DataTransfer;

/// <summary>
/// The import and export limits (section <c>DataTransfer</c>): the request-body limit, and the largest file of an area
/// that sets no limit of its own. There is no item count limit.
/// </summary>
public sealed class DataTransferOptions
{
    public const string SectionName = "DataTransfer";

    public long MaxImportFileBytes { get; set; } = DefaultMaxImportFileBytes;

    /// <summary>5 MiB: the default of every area (<see cref="Areas.TransferArea.MaxImportFileBytes"/>).</summary>
    public const long DefaultMaxImportFileBytes = 5 * 1024 * 1024;
}
