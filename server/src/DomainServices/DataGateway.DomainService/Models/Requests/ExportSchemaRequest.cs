using Blocks.Genesis;

namespace DataGateway.DomainService.Models;

public class ExportSchemaRequest
{
    public string? MessageCoRelationId { get; set; }
    public SchemaExportOption ExportOption { get; set; }

    /// <summary>
    /// The schemas to export, by stored <c>SchemaName</c> (exact match). Null or empty exports every non-system
    /// schema; unknown and system names are left out without an error.
    /// </summary>
    public List<string>? SchemaNames { get; set; }
}

[Flags]
public enum SchemaExportOption
{
    Schema = 0,            // schema structure + access levels (Read/Write/Edit/Delete) from SchemaDefinition
    AccessPolicies = 1,  // additionally include RLS and CLS policies from DataAccessPolicy
    ValidationRules = 2, // additionally include per-field validation rules
    Indexes = 4,         // additionally include each schema's SchemaIndexDefinition rows
    All = AccessPolicies | ValidationRules | Indexes
}
