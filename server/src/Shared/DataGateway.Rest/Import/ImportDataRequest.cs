namespace DataGateway.Rest.Import;

/// <summary>The body of <c>POST schema-exchange/import-data</c> (spec #385 §6.1). Every field is checked by the service.</summary>
public sealed class ImportDataRequest
{
    public string? SchemaName { get; set; }
    public string? FileId { get; set; }
    public string? MessageCoRelationId { get; set; }
}
