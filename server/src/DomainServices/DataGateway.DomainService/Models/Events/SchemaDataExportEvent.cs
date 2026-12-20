namespace DataGateway.DomainService.Models.Events;

/// <summary>
/// Queued by <c>POST schema-exchange/export-data</c>: export every record of one schema of <see cref="ProjectKey"/> as a
/// JSON file (spec #345 §6.3). Built by the server only: the project is the caller's token project, never the body's.
/// </summary>
public class SchemaDataExportEvent
{
    public required string FileId { get; set; }
    public required string ProjectKey { get; set; }
    public required string SchemaName { get; set; }
    public string? MessageCoRelationId { get; set; }
    public string? CallerUserId { get; set; }
    public string? CallerTenantId { get; set; }
    public string? CallerOrganizationId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
