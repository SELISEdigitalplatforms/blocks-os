namespace Functions.DomainService.TenantApp
{
    /// <summary>Names shared by the Tenant Function App parts (collections, Redis keys).</summary>
    public static class FunctionAppConstants
    {
        // ---- root database (one document per tenant) ----
        public const string TenantsCollection = "FunctionAppTenants";

        // ---- tenant database ----
        // Runs, run logs, builds, pod events, minute stats and deploy history are not stored by OS: the Function BE owns
        // them and the console reads them from its user API.
        public const string AuditEventsCollection = "FunctionAppAuditEvents";
        public const string BlobsCollection = "FunctionWorkspaceBlobs";
        public const string CommitsCollection = "FunctionWorkspaceCommits";
        public const string HeadsCollection = "FunctionWorkspaceHeads";
        public const string WorkingCopiesCollection = "FunctionWorkingCopies";
        public const string LockfilesCollection = "FunctionAppLockfiles";
        public const string SavedRequestsCollection = "FunctionAppSavedRequests";

        /// <summary>OS audit entries are kept this long (TTL on ReceivedAt).</summary>
        public static readonly TimeSpan AuditRetention = TimeSpan.FromDays(365);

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
