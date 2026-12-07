namespace Blocks.DataTransfer.Contracts;

public sealed class ImportPreview
{
    /// <summary>One per item, in item order.</summary>
    public IReadOnlyList<PreviewRow> Rows { get; set; } = [];

    public SecretNameCheck Secrets { get; set; } = new();
}
