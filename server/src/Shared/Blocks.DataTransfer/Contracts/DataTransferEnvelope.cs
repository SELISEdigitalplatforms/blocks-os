namespace Blocks.DataTransfer.Contracts;

/// <summary>The file every export writes and every import reads (one shape for 1 and N items; no content hash).</summary>
public sealed class DataTransferEnvelope<TItem>
{
    public string Format { get; set; } = string.Empty;

    public int SchemaVersion { get; set; }

    public DateTime ExportedAt { get; set; }

    public EnvelopeSource? Source { get; set; }

    public IReadOnlyList<TItem> Items { get; set; } = [];

    public IReadOnlyList<string> SecretNames { get; set; } = [];

    public IReadOnlyList<MaskedValue> MaskedValues { get; set; } = [];
}
