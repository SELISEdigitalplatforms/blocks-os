namespace Blocks.DataTransfer.Contracts;

/// <summary>A value hidden in the file: <c>masked</c> (<c>***</c>) or <c>cleared</c> by view masking at export.</summary>
public sealed class MaskedValue
{
    public const string KindMasked = "masked";
    public const string KindCleared = "cleared";

    /// <summary>The item's zero-based index in <c>items</c>, as a string.</summary>
    public string ItemKey { get; set; } = string.Empty;

    public string Field { get; set; } = string.Empty;

    public string Kind { get; set; } = KindMasked;
}
