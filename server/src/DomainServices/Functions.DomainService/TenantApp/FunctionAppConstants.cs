namespace Functions.DomainService.TenantApp
{
    /// <summary>Names shared by the Tenant Function App parts (collections). OS uses no functions Redis key.</summary>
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

        /// <summary>Kubernetes namespace of a tenant (service: <c>fn-&lt;id lowercased&gt;</c>).</summary>
        public static string NamespaceOf(string tenantId) => "fn-" + tenantId.ToLowerInvariant();
    }
}
