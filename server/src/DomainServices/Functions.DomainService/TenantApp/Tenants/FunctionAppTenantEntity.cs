using MongoDB.Bson.Serialization.Attributes;

namespace Functions.DomainService.TenantApp.Tenants
{
    /// <summary>
    /// Function App state of one tenant (root database, <c>FunctionAppTenants</c>, id = tenant id). Created on the
    /// first settings change or login issue (at the latest by the first deploy). Holds names only: login passwords
    /// live in the secret store. An old <c>Runtime</c> field (old | pods) is ignored.
    /// </summary>
    [BsonIgnoreExtraElements]
    public sealed class FunctionAppTenantEntity
    {
        [BsonId]
        public string TenantId { get; set; } = string.Empty;

        /// <summary>Kubernetes namespace of the tenant pods (<c>fn-&lt;id lowercased&gt;</c>); maps a start token to this tenant.</summary>
        public string Namespace { get; set; } = string.Empty;

        /// <summary>Change version: grows with every change pods must see (bootstrap tenant.version, change signals).</summary>
        public long Version { get; set; }

        /// <summary>Non-secret settings given to functions as ctx.config.</summary>
        public Dictionary<string, string> Config { get; set; } = [];

        /// <summary>Names of the tenant secrets functions may read (ctx.secrets.get). Anything else answers 404.</summary>
        public List<string> SecretNames { get; set; } = [];

        /// <summary>Functions the owner paused (503 FN_FUNCTION_PAUSED in the pods).</summary>
        public List<string> PausedFunctions { get; set; } = [];

        /// <summary>WebSocket connections of the functions are allowed. A record written before this field existed reads as on.</summary>
        public bool WebSocketsEnabled { get; set; } = true;

        /// <summary>Workflow function steps may call the functions. A record written before this field existed reads as on.</summary>
        public bool WorkflowStepEnabled { get; set; } = true;

        /// <summary>The plan OS keeps for the project (written into the tenant snapshot); null = the service defaults.</summary>
        public FunctionAppPlan? Plan { get; set; }

        public string? RedisUser { get; set; }
        public string? MongoUser { get; set; }
        public string? MongoDatabase { get; set; }
        public DateTime? LoginsIssuedAt { get; set; }

        /// <summary>The commit live in the pods (set by a successful deploy callback); Actions route by its settings.</summary>
        public string? DeployedCommitId { get; set; }

        /// <summary>The commit live before <see cref="DeployedCommitId"/> (what a rollback goes back to).</summary>
        public string? PreviousCommitId { get; set; }

        public DateTime UpdatedAt { get; set; }
        public string? UpdatedBy { get; set; }
    }
}
