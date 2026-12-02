using MongoDB.Bson.Serialization.Attributes;

namespace Functions.DomainService.TenantApp.Tenants
{
    /// <summary>
    /// Function App state of one tenant (root database, <c>FunctionAppTenants</c>, id = tenant id). No document, or
    /// <see cref="Runtime"/> <c>old</c>, means the old runner path; rollback = set the runtime back to <c>old</c>.
    /// Holds names only: login passwords live in the secret store.
    /// </summary>
    [BsonIgnoreExtraElements]
    public sealed class FunctionAppTenantEntity
    {
        [BsonId]
        public string TenantId { get; set; } = string.Empty;

        /// <summary><c>old</c> (default) or <c>pods</c>.</summary>
        public string Runtime { get; set; } = FunctionAppConstants.RuntimeOld;

        /// <summary>Kubernetes namespace of the tenant pods (<c>fn-&lt;id lowercased&gt;</c>); maps a start token to this tenant.</summary>
        public string Namespace { get; set; } = string.Empty;

        /// <summary>Change version: grows with every change pods must see (bootstrap tenant.version, change signals).</summary>
        public long Version { get; set; }

        /// <summary>Non-secret settings given to functions as ctx.config.</summary>
        public Dictionary<string, string> Config { get; set; } = [];

        /// <summary>Names of the tenant secrets functions may read (ctx.secret). Anything else answers 404.</summary>
        public List<string> SecretNames { get; set; } = [];

        /// <summary>Functions the owner paused (503 FN_FUNCTION_PAUSED in the pods).</summary>
        public List<string> PausedFunctions { get; set; } = [];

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
