using System.Text.RegularExpressions;
using Blocks.Genesis;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Logins
{
    /// <summary>Creates or updates the tenant's Redis ACL user. Idempotent: the same call twice leaves the same user.</summary>
    public interface ITenantRedisLoginIssuer
    {
        Task ApplyAsync(string tenantId, string username, string password, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Creates or updates the tenant's DB user: readWrite on the tenant database (its one <c>Tenants.DBName</c>) only,
    /// nothing else. One tenant = one database; there is no separate function database. Idempotent.
    /// </summary>
    public interface ITenantMongoLoginIssuer
    {
        /// <summary>False when no tenant database is configured (pods then get no DB login).</summary>
        bool IsConfigured { get; }

        /// <summary>The tenant database name (<c>Tenants.DBName</c>).</summary>
        string DatabaseOf(string tenantId);

        Task ApplyAsync(string tenantId, string username, string password, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// A message bus rule limited to the tenant queue. The pods contract has no bus login (Actions reach the pods
    /// through the Redis inbox), so the default issues nothing; a real bus rule plugs in here.
    /// </summary>
    public interface ITenantBusRuleIssuer
    {
        Task ApplyAsync(string tenantId, CancellationToken cancellationToken = default);
    }

    /// <summary>Tenant ids the Function App accepts (they become Redis key patterns and a namespace: no glob characters).</summary>
    public static partial class FunctionAppTenantIds
    {
        [GeneratedRegex("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,58}[A-Za-z0-9])?$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex Pattern();

        public static bool IsValid(string? tenantId)
        {
            if (string.IsNullOrEmpty(tenantId)) return false;
            try
            {
                return Pattern().IsMatch(tenantId);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        public static void Require(string? tenantId)
        {
            if (!IsValid(tenantId)) throw FunctionAppException.BadRequest("The project id cannot be used by the function app.");
        }
    }

    /// <inheritdoc cref="ITenantRedisLoginIssuer"/>
    public sealed class RedisAclLoginIssuer : ITenantRedisLoginIssuer
    {
        private readonly ICacheClient _cache;

        public RedisAclLoginIssuer(ICacheClient cache)
        {
            _cache = cache;
        }

        /// <summary>
        /// The ACL rule: only <c>fn:{t}:*</c> keys and channels; every command but admin and dangerous ones (INFO is
        /// kept: the client's ready check needs it); and no command that lists or touches what is outside the
        /// tenant's patterns or is server-wide (SCAN, PUBSUB, FUNCTION, SCRIPT FLUSH/KILL, SELECT ...).
        /// EVAL stays: commands inside a script are checked against the same rule.
        /// </summary>
        public static List<object> AclArguments(string tenantId, string username, string password)
        {
            var prefix = FunctionAppConstants.TenantKeyPrefix(tenantId);
            return
            [
                "SETUSER", username, "reset", "on", ">" + password,
                "~" + prefix + "*", "&" + prefix + "*",
                "+@all", "-@admin", "-@dangerous", "+info",
                "-scan", "-keys", "-randomkey", "-pubsub", "-select", "-dbsize", "-memory",
                "-function", "-fcall", "-fcall_ro", "-script|flush", "-script|kill",
            ];
        }

        public async Task ApplyAsync(string tenantId, string username, string password, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            await _cache.CacheDatabase().ExecuteAsync("ACL", AclArguments(tenantId, username, password), StackExchange.Redis.CommandFlags.None);
        }
    }

    /// <inheritdoc cref="ITenantMongoLoginIssuer"/>
    public sealed class MongoTenantLoginIssuer : ITenantMongoLoginIssuer
    {
        private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase) { "admin", "local", "config" };

        private readonly IDbContextProvider _db;
        private readonly ITenants _tenants;
        private readonly FunctionAppOptions _options;

        public MongoTenantLoginIssuer(IDbContextProvider db, ITenants tenants, IOptions<FunctionAppOptions> options)
        {
            _db = db;
            _tenants = tenants;
            _options = options.Value;
        }

        public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.Mongo.Url);

        public string DatabaseOf(string tenantId)
        {
            var (name, _) = _tenants.GetTenantDatabaseConnectionString(tenantId);
            return Checked(name);
        }

        private static string Checked(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw FunctionAppException.Unavailable("The project has no database.");
            if (Reserved.Contains(name)) throw FunctionAppException.BadRequest("The tenant database name is reserved.");
            return name;
        }

        public async Task ApplyAsync(string tenantId, string username, string password, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            var (name, connection) = _tenants.GetTenantDatabaseConnectionString(tenantId);
            if (string.IsNullOrEmpty(connection)) throw FunctionAppException.Unavailable("The project has no database connection.");

            var databaseName = Checked(name);
            var database = _db.GetDatabase(connection, databaseName);
            var roles = new BsonArray { new BsonDocument { { "role", "readWrite" }, { "db", databaseName } } };
            var info = await database.RunCommandAsync<BsonDocument>(new BsonDocument("usersInfo", username), cancellationToken: cancellationToken);
            var exists = info.TryGetValue("users", out var users) && users.AsBsonArray.Count > 0;
            var command = exists
                ? new BsonDocument { { "updateUser", username }, { "pwd", password }, { "roles", roles } }
                : new BsonDocument { { "createUser", username }, { "pwd", password }, { "roles", roles } };
            await database.RunCommandAsync<BsonDocument>(command, cancellationToken: cancellationToken);
        }
    }

    /// <inheritdoc cref="ITenantBusRuleIssuer"/>
    public sealed class NoBusRuleIssuer : ITenantBusRuleIssuer
    {
        public Task ApplyAsync(string tenantId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
