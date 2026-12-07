namespace Blocks.DataTransfer;

/// <summary>
/// The import and export limits (section <c>DataTransfer</c>). One value is the largest import file, the largest
/// Workflow or Scheduler export file and the preview and apply request-body limit; the other is the most items in one
/// file, export, preview and apply.
/// </summary>
public sealed class DataTransferOptions
{
    public const string SectionName = "DataTransfer";

    /// <summary>5 MiB.</summary>
    public long MaxImportFileBytes { get; set; } = 5 * 1024 * 1024;

    public int MaxImportItems { get; set; } = 200;
}
