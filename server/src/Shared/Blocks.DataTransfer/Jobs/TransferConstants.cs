namespace Blocks.DataTransfer.Jobs;

/// <summary>The areas that export or import through transfer jobs.</summary>
public static class TransferAreas
{
    public const string Workflow = "workflow";
    public const string Scheduler = "scheduler";
    public const string Logs = "logs";
    public const string Traces = "traces";

    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal) { Workflow, Scheduler, Logs, Traces };

    public static bool IsValid(string? area) => area is not null && All.Contains(area);
}

public static class TransferKinds
{
    public const string Export = "export";
    public const string Import = "import";
}

/// <summary>A job's status. <c>Ready</c> ends an export, <c>Done</c> an import; <c>Expired</c> is for exports only.</summary>
public static class TransferStatuses
{
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string Ready = "Ready";
    public const string Done = "Done";
    public const string Failed = "Failed";
    public const string Expired = "Expired";
}

public static class DataTransferQueues
{
    /// <summary>The job queue, consumed by the main Worker's logic part.</summary>
    public const string Jobs = "blocks_logic_data_transfer_listener";

    /// <summary>The heavy-job gate kind (<c>Worker:HeavyJobs:DataTransfer:Max</c>, default 2).</summary>
    public const string GateKind = "DataTransfer";
}

/// <summary>The two Console built-in notifications every area shares.</summary>
public static class TransferNotificationNames
{
    public const string ExportFinished = Blocks.Notifications.BuiltInNotificationNames.ExportFinished;
    public const string ImportFinished = Blocks.Notifications.BuiltInNotificationNames.ImportFinished;
}

/// <summary>The message: the job id only. Tenant and requester travel in Genesis's SecurityContext header.</summary>
public sealed class DataTransferJobMessage
{
    public string JobId { get; set; } = string.Empty;
}
