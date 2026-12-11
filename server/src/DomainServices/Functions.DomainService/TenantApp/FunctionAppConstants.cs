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

        /// <summary>
        /// Most items the tenant inbox may hold before OS stops adding (the pods are far behind or stopped). A new item
        /// over it is dropped with a warning and the <c>fn_inbox_dropped_full</c> counter, so a stuck tenant cannot fill
        /// the shared Redis. 50,000 items of at most 64 KB data each.
        /// </summary>
        public const long InboxMaxLength = 50_000;

        /// <summary>
        /// Marker of one inbox item already written (<c>SET NX EX</c>): an Action delivered twice (both action queues,
        /// a bus redelivery) is written once per idempotency key.
        /// </summary>
        public static string InboxOnceKey(string tenantId, string idempotencyKey) => $"{TenantKeyPrefix(tenantId)}idem:q:{idempotencyKey}";

        /// <summary>How long an inbox write marker is kept.</summary>
        public static readonly TimeSpan InboxOnceTtl = TimeSpan.FromDays(1);

        /// <summary>Change signal stream of a tenant.</summary>
        public static string ChangeStream(string tenantId) => $"{TenantKeyPrefix(tenantId)}changes";

        /// <summary>Kubernetes namespace of a tenant (service: <c>fn-&lt;id lowercased&gt;</c>).</summary>
        public static string NamespaceOf(string tenantId) => "fn-" + tenantId.ToLowerInvariant();
    }
}
