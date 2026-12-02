namespace Functions.DomainService.Utils
{
    /// <summary>Old function collection names (read by the one-time move) and retention values the Function App reuses.</summary>
    public static class FunctionsConstants
    {
        public const string FunctionsCollection = "Functions";

        /// <summary>
        /// Function events (logic-owned, not Genesis entities): the trigger event names of a function, per
        /// function (draft, <c>VersionId</c> null) and per deployed version.
        /// </summary>
        public const string FunctionEventSettingsCollection = "FunctionEventSettings";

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
