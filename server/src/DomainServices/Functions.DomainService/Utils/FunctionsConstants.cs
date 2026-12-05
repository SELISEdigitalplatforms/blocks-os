namespace Functions.DomainService.Utils
{
    /// <summary>Retention values the Function App reuses.</summary>
    public static class FunctionsConstants
    {
        /// <summary>Runs older than this are eligible for TTL deletion.</summary>
        public static readonly TimeSpan RunRetention = TimeSpan.FromDays(30);

        /// <summary>Run logs older than this are eligible for TTL deletion.</summary>
        public static readonly TimeSpan RunLogRetention = TimeSpan.FromDays(30);

        /// <summary>Audit events older than this are eligible for TTL deletion.</summary>
        public static readonly TimeSpan AuditRetention = TimeSpan.FromDays(365);

        /// <summary>Builds older than this are eligible for TTL deletion, successful or not.</summary>
        public static readonly TimeSpan BuildRetention = TimeSpan.FromDays(14);
    }
}
