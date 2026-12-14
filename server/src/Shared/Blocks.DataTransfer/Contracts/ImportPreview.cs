namespace Blocks.DataTransfer.Contracts;

public sealed class ImportPreview
{
    /// <summary>One per item, in item order.</summary>
    public IReadOnlyList<PreviewRow> Rows { get; set; } = [];

    public SecretNameCheck Secrets { get; set; } = new();

    /// <summary><c>createOnly</c> or <c>createOrUpdate</c>: what the area allows (<see cref="ImportModes"/>).</summary>
    public string Mode { get; set; } = ImportModes.CreateOnly;
}

/// <summary>Whether an area's import may update an existing item. Each area declares its mode in code.</summary>
public static class ImportModes
{
    public const string CreateOnly = "createOnly";
    public const string CreateOrUpdate = "createOrUpdate";
}
