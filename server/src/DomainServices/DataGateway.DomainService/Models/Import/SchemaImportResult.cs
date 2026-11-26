namespace DataGateway.DomainService.Models.Import;

/// <summary>What an import job did, sent in the <c>schema-import</c> notification.</summary>
public class SchemaImportResult
{
    public List<string> Created { get; } = [];
    public List<string> Updated { get; } = [];
    public List<string> Unchanged { get; } = [];
    public List<SchemaImportSkipped> Skipped { get; } = [];
    public List<SchemaImportFailedIndex> FailedIndexes { get; } = [];

    public int ImportedSchemaCount => Created.Count + Updated.Count;

    /// <summary>The reason of a schema the job left out because it changed after the review.</summary>
    public const string ChangedAfterPreview = "changedAfterPreview";

    /// <summary>The reason of a schema the job left out because it is now blocked: <c>blocked:&lt;reasonCode&gt;</c>.</summary>
    public static string BlockedReason(string? reasonCode) => $"blocked:{reasonCode}";
}

public record SchemaImportSkipped(string SchemaName, string Reason);

public record SchemaImportFailedIndex(string SchemaName, string IndexName, string Reason);
