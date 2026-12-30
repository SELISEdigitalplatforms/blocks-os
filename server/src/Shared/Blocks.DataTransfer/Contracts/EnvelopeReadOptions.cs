using System.Text.Json.Nodes;

namespace Blocks.DataTransfer.Contracts;

/// <summary>What <see cref="IDataTransferHelper.Unwrap"/> expects of a file.</summary>
public sealed class EnvelopeReadOptions
{
    public required string ExpectedFormat { get; init; }

    public required int CurrentVersion { get; init; }

    /// <summary>The largest file read; unset is <see cref="DataTransferOptions.MaxImportFileBytes"/>.</summary>
    public long? MaxFileBytes { get; init; }

    /// <summary>
    /// Reads a legacy (v0) file, one whose root has no <c>format</c>. Returns its items at the current version, or
    /// <c>null</c> when the root is not a legacy file. Leave unset when the feature has no legacy files.
    /// </summary>
    public Func<JsonNode, IReadOnlyList<JsonObject>?>? ReadLegacy { get; init; }
}
