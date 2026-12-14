using System.Text.Json.Nodes;

namespace Blocks.DataTransfer.Contracts;

/// <summary>One changed property found by <see cref="IDataTransferHelper.CheckDiff{T}"/>.</summary>
public sealed class FieldChange
{
    public string Field { get; set; } = string.Empty;

    public JsonNode? Mine { get; set; }

    public JsonNode? Incoming { get; set; }
}
