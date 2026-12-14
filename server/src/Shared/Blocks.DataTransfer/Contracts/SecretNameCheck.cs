namespace Blocks.DataTransfer.Contracts;

/// <summary>The secret names a file uses that are missing or duplicated in the caller's tenant. Names only.</summary>
public sealed class SecretNameCheck
{
    public IReadOnlyList<string> Missing { get; set; } = [];

    public IReadOnlyList<string> Duplicates { get; set; } = [];

    /// <summary>The secret store could not be read; both lists are empty.</summary>
    public bool Unavailable { get; set; }
}
