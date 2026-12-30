namespace DataGateway.DomainService.Models.Events;

/// <summary>
/// Queued by <c>POST schema-exchange/import-data</c>: import the records of one JSON file into one schema of
/// <see cref="ProjectKey"/>, all or nothing (spec #385 §6.2). Built by the server only: the project and caller come from
/// the console's token, never from the request body, and the event carries no file content.
/// </summary>
public class DataImportEvent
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
