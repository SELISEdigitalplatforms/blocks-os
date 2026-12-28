namespace Blocks.DataTransfer.Jobs;

/// <summary>The logic areas' names (<see cref="Areas.TransferArea.Area"/>); other features keep theirs with their area.</summary>
public static class TransferAreas
{
    public const string Workflow = "workflow";
    public const string Scheduler = "scheduler";
}

public static class TransferKinds
{
    public const string Export = "export";
    public const string Import = "import";

    /// <summary>One step of an environment migration (<see cref="Migration.TransferMigrationJobRunner"/>).</summary>
    public const string Migrate = "migrate";
}

/// <summary>A job's status. <c>Ready</c> ends an export, <c>Done</c> an import.</summary>
public static class TransferStatuses
{
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string Ready = "Ready";
    public const string Done = "Done";
    public const string Failed = "Failed";
}

public static class DataTransferQueues
{
    /// <summary>The logic part's job queue: the default of <see cref="Areas.TransferArea.JobQueue"/>.</summary>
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
