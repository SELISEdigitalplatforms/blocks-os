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
        public GatewayOptions Gateway { get; set; } = new();

        /// <summary>The cluster Gateway that serves <c>/api/fn</c> (the workflow "function" step calls it). Not a secret.</summary>
        public sealed class GatewayOptions
        {
            /// <summary>Base URL inside the cluster, e.g. <c>http://fn-gateway-envoy.envoy-gateway-system.svc</c>. Empty = the step fails with "not set up".</summary>
            public string BaseUrl { get; set; } = string.Empty;
        }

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
