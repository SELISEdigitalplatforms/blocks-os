namespace Blocks.DataTransfer.Contracts;

public sealed class ImportPreviewRequest<TItem>
{
    /// <summary>1..MaxImportItems items, at the current version.</summary>
    public IReadOnlyList<TItem> Items { get; set; } = [];

    /// <summary>From the unwrapped envelope: cleared values cannot be recomputed.</summary>
    public IReadOnlyList<MaskedValue> MaskedValues { get; set; } = [];

    /// <summary>0 for a legacy file, else the file's <c>schemaVersion</c>.</summary>
    public int SourceVersion { get; set; }
}
