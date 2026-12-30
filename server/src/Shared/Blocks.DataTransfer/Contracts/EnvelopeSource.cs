namespace Blocks.DataTransfer.Contracts;

/// <summary>
/// Where a file was exported. <see cref="TenantId"/> and <see cref="OrganizationId"/> decide whether id keys match
/// (<see cref="IDataTransferHelper.IsSamePlace"/>); a file without them (written before) comes from another place.
/// </summary>
public sealed class EnvelopeSource
{
    public string Environment { get; set; } = string.Empty;

    public string ProjectName { get; set; } = string.Empty;

    public string? TenantId { get; set; }

    public string? OrganizationId { get; set; }
}
