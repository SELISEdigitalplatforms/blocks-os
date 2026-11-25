using Blocks.Genesis;

namespace DataGateway.DomainService.Models;

public class ImportSchemaRequest
{
    public required string FileId { get; set; }
    public string? MessageCoRelationId { get; set; }

    /// <summary>The previewed file's content hash; null for a legacy file.</summary>
    public string? ContentHash { get; set; }

    /// <summary>The schemas to apply, each with the fingerprint the preview showed. Required (the preview comes first).</summary>
    public List<ImportSchemaItem>? Items { get; set; }
}

public class ImportSchemaItem
{
    public string SchemaName { get; set; } = string.Empty;

    /// <summary>The previewed <c>currentFingerprint</c>; null for a schema that did not exist.</summary>
    public string? ExpectedFingerprint { get; set; }
}
