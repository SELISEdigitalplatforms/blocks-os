using Functions.DomainService.Utils;

namespace Functions.DomainService.TenantApp
{
    /// <summary>Names shared by the Tenant Function App parts (collections, runtime modes, Redis keys).</summary>
    public static class FunctionAppConstants
    {
        /// <summary>Runtime mode of a tenant: the old runner path (default).</summary>
        public const string RuntimeOld = "old";

        /// <summary>Runtime mode of a tenant: the Tenant Function App pods.</summary>
        public const string RuntimePods = "pods";

        // ---- root database (one document per tenant / deploy) ----
        public const string TenantsCollection = "FunctionAppTenants";
        public const string DeploysCollection = "FunctionAppDeploys";
        public const string ServiceBatchesCollection = "FunctionAppServiceBatches";

        // ---- tenant database ----
        // Separate from the old runner's FunctionRuns / FunctionRunLogs / FunctionBuilds / FunctionAuditEvents: those
        // hold typed documents of the old path, and a migrated tenant keeps them readable.
        public const string RunsCollection = "FunctionAppRuns";
        public const string RunLogsCollection = "FunctionAppRunLogs";
        public const string MinuteStatsCollection = "FunctionMinuteStats";
        public const string PodEventsCollection = "FunctionPodEvents";
        public const string BuildsCollection = "FunctionAppBuilds";
        public const string AuditEventsCollection = "FunctionAppAuditEvents";
        public const string MonitorBatchesCollection = "FunctionAppMonitorBatches";
        public const string BlobsCollection = "FunctionWorkspaceBlobs";
        public const string CommitsCollection = "FunctionWorkspaceCommits";
        public const string HeadsCollection = "FunctionWorkspaceHeads";
        public const string WorkingCopiesCollection = "FunctionWorkingCopies";
        public const string LockfilesCollection = "FunctionAppLockfiles";

        // ---- retention (os-monitor.yaml; the old path's values are reused where they exist) ----
        public static readonly TimeSpan RunRetention = FunctionsConstants.RunRetention;
        public static readonly TimeSpan RunLogRetention = FunctionsConstants.RunLogRetention;
        public static readonly TimeSpan BuildRetention = FunctionsConstants.BuildRetention;
        public static readonly TimeSpan AuditRetention = FunctionsConstants.AuditRetention;
        public static readonly TimeSpan MinuteStatsRetention = TimeSpan.FromDays(7);
        public static readonly TimeSpan PodEventRetention = TimeSpan.FromDays(30);

        /// <summary>Seen batch ids are kept this long (longer than any sender retry).</summary>
        public static readonly TimeSpan BatchIdRetention = TimeSpan.FromDays(2);

        /// <summary>Change stream length kept (approximate).</summary>
        public const int ChangeStreamMaxLength = 1000;

        /// <summary>Redis key prefix of every tenant key (the only prefix the tenant ACL user may use).</summary>
        public static string TenantKeyPrefix(string tenantId) => $"fn:{{{tenantId}}}:";

        /// <summary>Tenant inbox stream (Actions, queue items, schedule fires).</summary>
        public static string InboxStream(string tenantId) => $"{TenantKeyPrefix(tenantId)}in";

        /// <summary>Change signal stream of a tenant.</summary>
        public static string ChangeStream(string tenantId) => $"{TenantKeyPrefix(tenantId)}changes";

        /// <summary>Kubernetes namespace of a tenant (service: <c>fn-&lt;id lowercased&gt;</c>).</summary>
        public static string NamespaceOf(string tenantId) => "fn-" + tenantId.ToLowerInvariant();
    }
}
