namespace Functions.DomainService.TenantApp
{
    /// <summary>
    /// Settings of the Tenant Function App (section <c>Functions:App</c>). OS never calls the blocks-functions service:
    /// the console calls it directly, and its results come on the bus.
    /// </summary>
    public sealed class FunctionAppOptions
    {
        public const string SectionName = "Functions:App";

        public NpmOptions Npm { get; set; } = new();

        /// <summary>npm registry search (package list in the editor).</summary>
        public sealed class NpmOptions
        {
            /// <summary>Registry base URL; ends with '/' when it has a path (e.g. a proxy repository).</summary>
            public string RegistryUrl { get; set; } = "https://registry.npmjs.org/";
            public int TimeoutSeconds { get; set; } = 5;
            public int CacheMinutes { get; set; } = 10;
        }
    }
}
