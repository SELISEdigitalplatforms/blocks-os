namespace Blocks.DataTransfer.Contracts;

/// <summary>The file every export writes and every import reads (one shape for 1 and N items).</summary>
public sealed class DataTransferEnvelope<TItem>
{
    public string Format { get; set; } = string.Empty;

    public int SchemaVersion { get; set; }

    public DateTime ExportedAt { get; set; }

    public EnvelopeSource? Source { get; set; }

    public IReadOnlyList<TItem> Items { get; set; } = [];

    /// <summary>One hash per item, in item order (<see cref="IDataTransferHelper.ComputeHash{T}"/>), so an import can tell later whether an item changed.</summary>
    public IReadOnlyList<string> ItemHashes { get; set; } = [];

    public IReadOnlyList<string> SecretNames { get; set; } = [];

    public IReadOnlyList<MaskedValue> MaskedValues { get; set; } = [];
}
