namespace DataGateway.DomainService.Models;

/// <summary>
/// Body of <c>POST schema-exchange/export-data</c> (spec #345 §6.1). A <c>projectKey</c> in the body is not read: the
/// project is the caller's token project.
/// </summary>
public class ExportSchemaDataRequest
{
    /// <summary>The exact stored <c>SchemaName</c> of a live, non-system entity. Checked by the service, not by binding.</summary>
    public string? SchemaName { get; set; }

    /// <summary>Echoed as the notification's <c>ResponseKey</c>.</summary>
    public string? MessageCoRelationId { get; set; }
}
