using System.Text.Json.Nodes;

namespace Blocks.DataTransfer.Migration;

/// <summary>One feature chosen for an environment migration, with its group's two switches.</summary>
public sealed class TransferMigrationChoice
{
    /// <summary>The feature's area name, e.g. <c>webhook</c>.</summary>
    public string Area { get; set; } = string.Empty;

    /// <summary>Changed items are updated; otherwise they are left as they are.</summary>
    public bool UpdateExisting { get; set; }

    /// <summary>Secrets are read in the source and saved as new secrets in the target.</summary>
    public bool CopySecrets { get; set; }
}

/// <summary>One step as it runs: where from, where to, and the step's switches.</summary>
public sealed record TransferMigrationRun(string SourceTenantId, string TargetTenantId, bool UpdateExisting, bool CopySecrets, string JobId);

/// <summary>What a step would do in the target, counted; nothing is written.</summary>
public sealed class TransferMigrationReview
{
    public string Area { get; set; } = string.Empty;

    public int New { get; set; }

    public int Update { get; set; }

    /// <summary>Same here, or changed while the group's update switch is off.</summary>
    public int Unchanged { get; set; }

    /// <summary>Items that can't move, each in <see cref="Issues"/>.</summary>
    public int Blocked { get; set; }

    public IReadOnlyList<TransferMigrationIssue> Issues { get; set; } = [];

    /// <summary>Set when the whole step can't be reviewed (e.g. the feature isn't served here).</summary>
    public string? ReasonCode { get; set; }
}

/// <summary>An item that can't move, and why.</summary>
public sealed class TransferMigrationIssue
{
    public string? Name { get; set; }

    public string Code { get; set; } = string.Empty;

    public IReadOnlyDictionary<string, JsonNode?>? Values { get; set; }
}

/// <summary>A step in a started migration: its area, the queue it runs on and its switches.</summary>
public sealed class TransferMigrationStepPlan
{
    public string Area { get; set; } = string.Empty;

    public string Queue { get; set; } = string.Empty;

    public bool UpdateExisting { get; set; }

    public bool CopySecrets { get; set; }
}

/// <summary>A started migration, carried by each step job: every step in order and the one this job runs.</summary>
public sealed class TransferMigrationPlan
{
    public string MigrationId { get; set; } = string.Empty;

    /// <summary>The database the migration record is in (where it was started).</summary>
    public string RecordTenantId { get; set; } = string.Empty;

    public string SourceTenantId { get; set; } = string.Empty;

    public string TargetTenantId { get; set; } = string.Empty;

    public IReadOnlyList<TransferMigrationStepPlan> Steps { get; set; } = [];

    public int Index { get; set; }
}

/// <summary>Statuses of a migration and of its steps.</summary>
public static class TransferMigrationStatuses
{
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string Done = "Done";
    public const string Failed = "Failed";
}

/// <summary>A migration and its steps, for the environment card and its details.</summary>
public sealed class TransferMigrationRecord
{
    public string Id { get; set; } = string.Empty;

    public string TenantGroupId { get; set; } = string.Empty;

    public string ProjectKey { get; set; } = string.Empty;

    public string TargetedProjectKey { get; set; } = string.Empty;

    public string CreatedBy { get; set; } = string.Empty;

    public DateTime CreatedDate { get; set; }

    public string Status { get; set; } = TransferMigrationStatuses.Queued;

    public List<TransferMigrationStepRecord> Steps { get; set; } = [];
}

public sealed class TransferMigrationStepRecord
{
    public string Area { get; set; } = string.Empty;

    public string Status { get; set; } = TransferMigrationStatuses.Queued;

    public string? JobId { get; set; }

    public string? ReasonCode { get; set; }

    public int Created { get; set; }

    public int Updated { get; set; }

    public int Skipped { get; set; }

    public int Failed { get; set; }

    /// <summary>The rows that failed or could not move, with their reasons.</summary>
    public List<TransferMigrationProblem> Problems { get; set; } = [];

    public DateTime? FinishedAt { get; set; }
}

/// <summary>A row of a step that failed or was left out, with its reason and the reason's values as text.</summary>
public sealed class TransferMigrationProblem
{
    public string? Name { get; set; }

    public string Outcome { get; set; } = string.Empty;

    public string? ReasonCode { get; set; }

    public Dictionary<string, string?>? Values { get; set; }
}
