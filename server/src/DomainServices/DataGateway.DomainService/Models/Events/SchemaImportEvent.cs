namespace DataGateway.DomainService.Models.Events;

public class SchemaImportEvent
{
    public required string FileId { get; set; }
    public required string ProjectKey { get; set; }
    public string? MessageCoRelationId { get; set; }
    public string? CallerUserId { get; set; }
    public string? CallerTenantId { get; set; }
    public string? CallerOrganizationId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>The file's content hash the apply was checked against; null for a legacy file (and before the review).</summary>
    public string? ContentHash { get; set; }

    /// <summary>
    /// The schemas the admin selected after the review, with what the API saw. Null for an event queued before the
    /// review existed: such an event imports every schema of the file without stale checks.
    /// </summary>
    public List<SchemaImportEventItem>? Items { get; set; }

    /// <summary>
    /// Environment migration: the reviewed import only adds and updates. Policies, validation rows and indexes that the
    /// project has and the file does not are kept. False (the default, the console import) makes them match the file.
    /// </summary>
    public bool NeverDelete { get; set; }
}

/// <summary>One selected schema of an import, as checked by the apply API (computed server-side, never taken from the request).</summary>
public class SchemaImportEventItem
{
    public string SchemaName { get; set; } = string.Empty;

    /// <summary>The schema's fingerprint at the apply check; null when it did not exist.</summary>
    public string? ExpectedFingerprint { get; set; }

    /// <summary>The per-part hashes at the apply check; a part out of scope is null.</summary>
    public SchemaImportPartHashes ExpectedParts { get; set; } = new();

    /// <summary>The planned unique-index operations of the IsUniqueData rule (no Indexes in the file), replayed by the job.</summary>
    public List<UniqueIndexOp> UniqueIndexOps { get; set; } = [];
}

/// <summary>The hash of each part of a schema's state; null for a part the file does not carry.</summary>
public class SchemaImportPartHashes
{
    public string? Schema { get; set; }
    public string? Policies { get; set; }
    public string? Validations { get; set; }
    public string? Indexes { get; set; }
}

/// <summary>A create or drop of a field's own auto-managed unique index.</summary>
public class UniqueIndexOp
{
    public const string Create = "create";
    public const string Drop = "drop";

    public string FieldName { get; set; } = string.Empty;

    /// <summary><see cref="Create"/> or <see cref="Drop"/>.</summary>
    public string Op { get; set; } = string.Empty;

    public string IndexName { get; set; } = string.Empty;
}
