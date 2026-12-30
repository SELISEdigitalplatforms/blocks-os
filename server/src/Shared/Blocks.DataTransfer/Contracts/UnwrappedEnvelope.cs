using System.Text.Json.Nodes;

namespace Blocks.DataTransfer.Contracts;

/// <summary>
/// A checked file. <see cref="Items"/> are at the current version; <see cref="SchemaVersion"/> is the file's (0 for a
/// legacy file). <see cref="SecretNames"/> is informational: features recompute it from the items.
/// </summary>
public sealed class UnwrappedEnvelope
{
    public string Format { get; set; } = string.Empty;

    public int SchemaVersion { get; set; }

    public bool IsLegacy { get; set; }

    public DateTime? ExportedAt { get; set; }

    public EnvelopeSource? Source { get; set; }

    public IReadOnlyList<JsonObject> Items { get; set; } = [];

    /// <summary>The file's item hashes in item order; empty for a legacy or older file, or when they do not match the items one to one.</summary>
    public IReadOnlyList<string> ItemHashes { get; set; } = [];

    public IReadOnlyList<string> SecretNames { get; set; } = [];

    public IReadOnlyList<MaskedValue> MaskedValues { get; set; } = [];
}
