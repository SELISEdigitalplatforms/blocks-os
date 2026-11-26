namespace DataGateway.DomainService.Models.Events;

public class SchemaExportEvent
{
    public required string FileId { get; set; }
    public required string ProjectKey { get; set; }
    public string? MessageCoRelationId { get; set; }
    public SchemaExportOption ExportOption { get; set; }
    /// <summary>The schemas to export; null (as in events queued before it existed) or empty exports all.</summary>
    public List<string>? SchemaNames { get; set; }
    public string? CallerUserId { get; set; }
    public string? CallerTenantId { get; set; }
    public string? CallerOrganizationId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
