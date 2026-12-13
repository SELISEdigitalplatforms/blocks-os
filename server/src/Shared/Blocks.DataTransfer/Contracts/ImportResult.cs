using System.Text.Json.Nodes;

namespace Blocks.DataTransfer.Contracts;

public sealed class ImportResult
{
    public string Format { get; set; } = string.Empty;

    public int Created { get; set; }
    public int Updated { get; set; }

    public int Skipped { get; set; }

    public int Failed { get; set; }

    /// <summary>One per item, in item order.</summary>
    public IReadOnlyList<ImportResultRow> Rows { get; set; } = [];

    /// <summary>A result whose counts are the number of rows with each outcome.</summary>
    public static ImportResult From(string format, IReadOnlyList<ImportResultRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return new ImportResult
        {
            Format = format,
            Created = rows.Count(r => r.Outcome == ImportResultRow.OutcomeCreated),
            Updated = rows.Count(r => r.Outcome == ImportResultRow.OutcomeUpdated),
            Skipped = rows.Count(r => r.Outcome == ImportResultRow.OutcomeSkipped),
            Failed = rows.Count(r => r.Outcome == ImportResultRow.OutcomeFailed),
            Rows = rows,
        };
    }
}

public sealed class ImportResultRow
{
    public const string OutcomeCreated = "created";
    public const string OutcomeUpdated = "updated";
    public const string OutcomeSkipped = "skipped";
    public const string OutcomeFailed = "failed";

    public string Key { get; set; } = string.Empty;

    public string? Name { get; set; }

    public string Outcome { get; set; } = OutcomeSkipped;

    /// <summary>Set when created or updated (the updated item's id).</summary>
    public string? NewId { get; set; }

    /// <summary>Set when failed, and <c>SKIPPED_BY_USER</c> when skipped.</summary>
    public string? ReasonCode { get; set; }

    /// <summary>The reason code's values, e.g. <c>REFERENCE_MISSING { kind, name }</c>.</summary>
    public IReadOnlyDictionary<string, JsonNode?>? Values { get; set; }

    /// <summary>Workflows only.</summary>
    public IReadOnlyList<ImportWebhookUrl>? WebhookUrls { get; set; }
}

public sealed class ImportWebhookUrl
{
    public const string KindTenantInPath = "tenantInPath";
    public const string KindTenantFromHeader = "tenantFromHeader";

    /// <summary>The new trigger node id, which is the webhook id.</summary>
    public string NodeId { get; set; } = string.Empty;

    public string Kind { get; set; } = KindTenantInPath;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "A relative webhook path in the wire contract (#282 6.6).")]
    public string Url { get; set; } = string.Empty;
}
