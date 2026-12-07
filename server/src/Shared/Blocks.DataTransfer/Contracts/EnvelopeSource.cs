namespace Blocks.DataTransfer.Contracts;

/// <summary>Where a file was exported. Shown in the preview only, never used for matching.</summary>
public sealed class EnvelopeSource
{
    public string Environment { get; set; } = string.Empty;

    public string ProjectName { get; set; } = string.Empty;
}
