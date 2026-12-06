namespace Functions.DomainService.TenantApp
{
    /// <summary>
    /// Settings of the Tenant Function App (section <c>Functions:App</c>). Secret values (signing key, callback and
    /// monitor tokens) come from the environment or the vault under these names; they are never written in a file.
    /// </summary>
    public sealed class FunctionAppOptions
    {
        public const string SectionName = "Functions:App";

        public RuntimeOptions Runtime { get; set; } = new();
        public RedisLoginOptions Redis { get; set; } = new();
        public MongoLoginOptions Mongo { get; set; } = new();
        public BlocksApiOptions Blocks { get; set; } = new();
        public ServiceOptions Service { get; set; } = new();
        public NpmOptions Npm { get; set; } = new();
        public GatewayOptions Gateway { get; set; } = new();
        public RunGrantOptions RunGrants { get; set; } = new();

        /// <summary>How the pods of a tenant reach OS (runtime API).</summary>
        public sealed class RuntimeOptions
        {
            /// <summary>OIDC issuer of the tenant cluster (service account tokens). Empty = bootstrap is off (503).</summary>
            public string ClusterIssuer { get; set; } = string.Empty;

            /// <summary>JWKS URL of the tenant cluster. Empty = taken from the issuer's OIDC discovery document.</summary>
            public string ClusterJwksUrl { get; set; } = string.Empty;

            /// <summary>Audience of the projected start token.</summary>
            public string Audience { get; set; } = "blocks-os";

            /// <summary>Service account of the tenant pods (<c>fn-app</c> in the rendered Deployment).</summary>
            public string ServiceAccountName { get; set; } = "fn-app";

            /// <summary>Life of a session token.</summary>
            public int SessionMinutes { get; set; } = 15;

            /// <summary>Bootstrap calls per minute per namespace (OS instance).</summary>
            public int BootstrapPerMinute { get; set; } = 30;

            /// <summary>Session calls (refresh, secrets) per minute per tenant (OS instance).</summary>
            public int CallsPerMinute { get; set; } = 1200;

            /// <summary>Monitor batches per minute per tenant (OS instance).</summary>
            public int MonitorBatchesPerMinute { get; set; } = 240;
        }

        /// <summary>The Redis the tenant pods use. OS applies the ACL users through its own Redis connection, so it must be the same server.</summary>
        public sealed class RedisLoginOptions
        {
            /// <summary>redis:// URL the pods connect to, without user and password. Empty = bootstrap answers 503.</summary>
            public string Url { get; set; } = string.Empty;
        }

        /// <summary>The tenant function database (ctx.db).</summary>
        public sealed class MongoLoginOptions
        {
            /// <summary>mongodb:// URL the pods connect to, without user and password. Empty = no DB login (ctx.db unavailable).</summary>
            public string Url { get; set; } = string.Empty;

            /// <summary>Database name; <c>{0}</c> is the tenant id in lower case.</summary>
            public string DatabaseFormat { get; set; } = "fn_{0}";
        }

        /// <summary>The project's Blocks API functions call with <c>ctx.blocks</c>. Empty base URL = not offered.</summary>
        public sealed class BlocksApiOptions
        {
            public string BaseUrl { get; set; } = string.Empty;
        }

        /// <summary>The blocks-functions service (deploys, control, live view) and its calls back to OS.</summary>
        public sealed class ServiceOptions
        {
            /// <summary>Base URL of the service. Empty = deploy and control answer 503.</summary>
            public string BaseUrl { get; set; } = string.Empty;

            /// <summary>Issuer of the tokens OS signs for the service (FN_OS_JWT_ISSUER).</summary>
            public string Issuer { get; set; } = "blocks-os";

            /// <summary>Audience of the tokens OS signs for the service (FN_OS_JWT_AUDIENCE).</summary>
            public string Audience { get; set; } = "blocks-functions";

            /// <summary>RSA private key (PEM) that signs service tokens. Set from the environment or vault only.</summary>
            public string SigningKeyPem { get; set; } = string.Empty;

            /// <summary>Bearer token the service sends with deploy callbacks (FN_OS_CALLBACK_TOKEN_FILE). Environment or vault only.</summary>
            public string CallbackToken { get; set; } = string.Empty;

            /// <summary>Bearer token of the service monitor batches (FN_OS_MONITOR_TOKEN_FILE). Empty = the callback token.</summary>
            public string MonitorToken { get; set; } = string.Empty;

            /// <summary>Time limit of one call (not of SSE streams).</summary>
            public int TimeoutSeconds { get; set; } = 15;
        }

        /// <summary>The cluster Gateway that serves <c>/api/fn</c> (the workflow "function" step calls it). Not a secret.</summary>
        public sealed class GatewayOptions
        {
            /// <summary>Base URL inside the cluster, e.g. <c>http://fn-gateway-envoy.envoy-gateway-system.svc</c>. Empty = the step fails with "not set up".</summary>
            public string BaseUrl { get; set; } = string.Empty;
        }

        /// <summary>
        /// Run grants: a later attempt of a function run gets a fresh token of the caller who started it (the old
        /// platform's delegated retries). On by default; set false as the off switch. The limits below apply when it is on.
        /// </summary>
        public sealed class RunGrantOptions
        {
            /// <summary>The longest a grant may live (also its fixed life).</summary>
            public const int MaxMinutes = 120;

            /// <summary>The most attempts one grant may get a token for (old retry policies allowed 5).</summary>
            public const int MaxAttemptsLimit = 10;

            /// <summary>Off = holding answers 503 and no token is issued.</summary>
            public bool Enabled { get; set; } = true;

            /// <summary>Life of a grant in minutes; at most <see cref="MaxMinutes"/>.</summary>
            public int Minutes { get; set; } = MaxMinutes;

            /// <summary>Live grants per project; more are refused (429).</summary>
            public int MaxPerTenant { get; set; } = 2000;

            /// <summary>Live grants per user in a project, so one user cannot use up the project's share.</summary>
            public int MaxPerUser { get; set; } = 200;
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
