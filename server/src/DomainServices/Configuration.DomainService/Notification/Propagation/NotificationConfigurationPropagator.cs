using System.Collections.Concurrent;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Microsoft.Extensions.Logging;
using Blocks.Notifications;
using Blocks.DataAccess.Notifications;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Configuration.DomainService.Notification.Propagation
{
    /// <summary>
    /// Copies a built-in notification config from the root tenant to the seed database and every other tenant
    /// database (disabled tenants included). Each target is written in the same shape the Genesis key-value
    /// store uses (<c>KeyValueStores</c>, key <c>notification-config:&lt;name&gt;</c>), and also to the old
    /// <c>NotificationConfigurations</c> collection while that collection still exists in the target.
    /// </summary>
    /// <remarks>
    /// Rules per target:
    /// <list type="bullet">
    /// <item><description>Missing: insert a copy, enabled.</description></item>
    /// <item><description>Existing built-in: overwrite every field except what the tenant set: <c>Scope</c>,
    /// <c>Audience</c>, <c>IsDisabled</c>, the channels (<c>LiveEnabled</c>, <c>PushEnabled</c>, <c>EnablePersistence</c>),
    /// <c>PushTemplate</c> and <c>RateLimitPerMinute</c>, and the identity (<c>ItemId</c>, <c>CreatedDate</c>,
    /// <c>CreatedBy</c>). The seed database is not a tenant: it takes the root's <c>Scope</c>, so a new project
    /// starts from the root's choice.</description></item>
    /// <item><description>Console-only built-in, or a dropped name: not copied; every built-in copy is deleted, in the
    /// seed database and every tenant (also one the project disabled or gave an <c>Audience</c>). A root row that is
    /// gone does the same.</description></item>
    /// <item><description>Existing custom config with that name: leave it, count a conflict.</description></item>
    /// <item><description>Delete: remove the target only when it is built-in.</description></item>
    /// </list>
    /// Every step is safe to repeat. One target failing does not stop the others.
    /// </remarks>
    public class NotificationConfigurationPropagator : INotificationConfigurationPropagator
    {
        public const string KeyValueCollectionName = "KeyValueStores";
        public const string LegacyCollectionName = "NotificationConfigurations";
        public const string TenantsCollectionName = "Tenants";
        public const string SeedDatabaseName = "BlocksConfiguration";
        public const string SeedTargetId = "seed:" + SeedDatabaseName;
        public const string KeyPrefix = "notification-config:";

        private const int MaxConcurrentTargets = 8;

        private readonly IDbContextProvider _dbContextProvider;
        private readonly IBlocksSecret _blocksSecret;
        private readonly ILogger<NotificationConfigurationPropagator> _logger;
        private readonly ITenantDbConnectionProtector _connectionProtector;

        public NotificationConfigurationPropagator(
            IDbContextProvider dbContextProvider,
            IBlocksSecret blocksSecret,
            ILogger<NotificationConfigurationPropagator> logger,
            ITenantDbConnectionProtector connectionProtector)
        {
            _dbContextProvider = dbContextProvider;
            _blocksSecret = blocksSecret;
            _logger = logger;
            _connectionProtector = connectionProtector;
        }

        public static string KeyFor(string name) => KeyPrefix + (name ?? string.Empty).Trim();

        public async Task<NotificationPropagationSummary> PropagateAsync(BuiltInNotificationConfigurationChangedEvent change)
        {
            var summary = new NotificationPropagationSummary
            {
                Name = change?.Name?.Trim() ?? string.Empty,
                Action = change?.Action ?? NotificationConfigurationChangeAction.Upsert
            };

            if (change is null || string.IsNullOrWhiteSpace(change.Name) || string.IsNullOrWhiteSpace(change.SourceTenantId))
            {
                summary.SkippedReason = "incomplete event";
                _logger.LogWarning("Notification config propagation skipped: incomplete event. Name={Name}", summary.Name);
                return summary;
            }

            // A registry outage is not an empty propagation: let it surface to the consumer.
            var registry = await ReadTenantRegistryAsync();

            var source = registry.FirstOrDefault(t => t.TenantId == change.SourceTenantId);
            if (source is null || !source.IsRootTenant)
            {
                summary.SkippedReason = "source is not the root tenant";
                _logger.LogWarning(
                    "Notification config propagation skipped: source tenant is not the root tenant. Name={Name} SourceTenantId={TenantId}",
                    summary.Name, change.SourceTenantId);
                return summary;
            }

            var sourceDatabase = OpenDatabase(source.DbConnectionString, source.DbName);
            var current = await ReadAsync(sourceDatabase, summary.Name);

            NotificationConfiguration? desired;
            if (current is null)
            {
                desired = null;
            }
            else if (current.IsBuiltIn)
            {
                // A Console-only or dropped built-in lives in the root tenant only: tenant copies are removed.
                desired = IsCopiedToTenants(current) ? current : null;
            }
            else
            {
                summary.SkippedReason = "source config is not built-in";
                _logger.LogInformation(
                    "Notification config propagation skipped: the root record is not built-in, tenant copies are left unchanged. Name={Name}",
                    summary.Name);
                return summary;
            }

            var effectiveAction = desired is null ? NotificationConfigurationChangeAction.Delete : NotificationConfigurationChangeAction.Upsert;
            if (effectiveAction != change.Action)
            {
                _logger.LogInformation(
                    "Notification config propagation follows the current root state. Name={Name} EventAction={EventAction} AppliedAction={AppliedAction}",
                    summary.Name, change.Action, effectiveAction);
            }
            summary.Action = effectiveAction;

            var targets = BuildTargets(registry, source);
            var results = new ConcurrentBag<NotificationPropagationResult>();
            using var semaphore = new SemaphoreSlim(MaxConcurrentTargets);
            await Task.WhenAll(targets.Select(target => ProcessTargetAsync(target, summary.Name, desired, semaphore, results)));
            summary.Results = results.OrderBy(r => r.TargetId, StringComparer.Ordinal).ToList();

            _logger.LogInformation(
                "Notification config propagation complete. Name={Name} Action={Action} Targets={Targets} Inserted={Inserted} Updated={Updated} Deleted={Deleted} NotPresent={NotPresent} Conflicts={Conflicts} Failed={Failed} ConflictTargets={ConflictTargets} FailedTargets={FailedTargets}",
                summary.Name,
                summary.Action,
                summary.Results.Count,
                summary.Count(NotificationPropagationOutcome.Inserted),
                summary.Count(NotificationPropagationOutcome.Updated),
                summary.Count(NotificationPropagationOutcome.Deleted),
                summary.Count(NotificationPropagationOutcome.NotPresent),
                summary.Count(NotificationPropagationOutcome.Conflict),
                summary.Count(NotificationPropagationOutcome.Failed),
                string.Join(",", summary.Results.Where(r => r.Outcome == NotificationPropagationOutcome.Conflict).Select(r => r.TargetId)),
                string.Join(",", summary.Results.Where(r => r.Outcome == NotificationPropagationOutcome.Failed).Select(r => r.TargetId)));

            return summary;
        }

        private sealed record TenantEntry(string TenantId, string DbName, string DbConnectionString, bool IsRootTenant);

        private sealed record Target(string TargetId, string DbName, string DbConnectionString);

        private async Task<List<TenantEntry>> ReadTenantRegistryAsync()
        {
            var collection = _dbContextProvider
                .GetDatabase(_blocksSecret.DatabaseConnectionString, _blocksSecret.RootDatabaseName)
                .GetCollection<BsonDocument>(TenantsCollectionName);

            // Only the routing fields; the rest of a tenant document (keys, salts) is never read here.
            var projection = Builders<BsonDocument>.Projection
                .Include("TenantId").Include("DBName").Include("DbConnectionString").Include("IsRootTenant");

            var documents = await collection.Find(FilterDefinition<BsonDocument>.Empty).Project(projection).ToListAsync();

            return documents
                .Select(d => new TenantEntry(
                    StringOf(d, "TenantId"),
                    StringOf(d, "DBName"),
                    StringOf(d, "DbConnectionString"),
                    d.TryGetValue("IsRootTenant", out var root) && root.IsBoolean && root.AsBoolean))
                .Where(t => !string.IsNullOrWhiteSpace(t.TenantId))
                .Select(WithPlainConnection)
                .ToList();
        }

        /// <summary>
        /// The registry holds the stored value, which may be encrypted (<c>enc:v1:...</c>). Targets are compared and
        /// grouped by the plain string, so it is decrypted here. A value that cannot be decrypted leaves the entry
        /// without a connection: that target fails on its own and the others still run.
        /// </summary>
        private TenantEntry WithPlainConnection(TenantEntry entry)
        {
            try
            {
                return entry with { DbConnectionString = _connectionProtector.Decrypt(entry.TenantId, entry.DbConnectionString) };
            }
            catch (TenantDbConnectionProtectionException ex)
            {
                _logger.LogWarning(ex, "Notification config propagation: tenant connection string cannot be decrypted. TenantId={TenantId}", entry.TenantId);
                return entry with { DbConnectionString = string.Empty };
            }
        }

        private static string StringOf(BsonDocument document, string field) =>
            document.TryGetValue(field, out var value) && value.IsString ? value.AsString : string.Empty;

        private List<Target> BuildTargets(List<TenantEntry> registry, TenantEntry source)
        {
            var targets = new List<Target>
            {
                new(SeedTargetId, SeedDatabaseName, _blocksSecret.DatabaseConnectionString)
            };

            targets.AddRange(registry
                .Where(t => !t.IsRootTenant && t.TenantId != source.TenantId)
                .Select(t => new Target(t.TenantId, t.DbName, t.DbConnectionString)));

            // Never write back into the source database, and write each database once.
            return targets
                .Where(t => !(t.DbName == source.DbName && t.DbConnectionString == source.DbConnectionString))
                .GroupBy(t => (t.DbConnectionString, t.DbName))
                .Select(g => g.First())
                .ToList();
        }

        private async Task ProcessTargetAsync(
            Target target,
            string name,
            NotificationConfiguration? desired,
            SemaphoreSlim semaphore,
            ConcurrentBag<NotificationPropagationResult> results)
        {
            await semaphore.WaitAsync();
            try
            {
                var database = OpenDatabase(target.DbConnectionString, target.DbName);
                var outcome = desired is null
                    ? await ApplyDeleteAsync(database, name)
                    : await ApplyUpsertAsync(database, desired, keepScope: target.TargetId != SeedTargetId);

                results.Add(new NotificationPropagationResult { TargetId = target.TargetId, Outcome = outcome });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Notification config propagation failed for a target. TargetId={TargetId} Name={Name} ErrorType={ErrorType}",
                    target.TargetId, name, ex.GetType().Name);
                results.Add(new NotificationPropagationResult
                {
                    TargetId = target.TargetId,
                    Outcome = NotificationPropagationOutcome.Failed,
                    ErrorType = ex.GetType().Name
                });
            }
            finally
            {
                semaphore.Release();
            }
        }

        private IMongoDatabase OpenDatabase(string connectionString, string databaseName)
        {
            if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(databaseName))
            {
                throw new InvalidOperationException("The tenant has no database settings.");
            }

            return _dbContextProvider.GetDatabase(connectionString, databaseName);
        }

        /// <summary>Reads a config the way the readers do: key-value store first, then the old collection.</summary>
        public static async Task<NotificationConfiguration?> ReadAsync(IMongoDatabase database, string name)
        {
            var (kv, _) = await ReadKeyValueAsync(database, name);
            if (kv is not null)
            {
                return kv;
            }

            return await LegacyExistsAsync(database) ? await ReadLegacyAsync(database, name) : null;
        }

        private static async Task<(NotificationConfiguration? Value, bool EntryExists)> ReadKeyValueAsync(IMongoDatabase database, string name)
        {
            var entry = await database.GetCollection<KeyValueEntry>(KeyValueCollectionName)
                .Find(Builders<KeyValueEntry>.Filter.Eq(e => e.Key, KeyFor(name)))
                .FirstOrDefaultAsync();

            if (entry is null || entry.Value is null || !entry.Value.IsBsonDocument)
            {
                return (null, entry is not null);
            }

            return (BsonSerializer.Deserialize<NotificationConfiguration>(entry.Value.AsBsonDocument), true);
        }

        private static async Task<bool> LegacyExistsAsync(IMongoDatabase database)
        {
            var names = await database.ListCollectionNamesAsync(new ListCollectionNamesOptions
            {
                Filter = new BsonDocument("name", LegacyCollectionName)
            });
            return await names.AnyAsync();
        }

        private static async Task<NotificationConfiguration?> ReadLegacyAsync(IMongoDatabase database, string name) =>
            await database.GetCollection<NotificationConfiguration>(LegacyCollectionName)
                .Find(Builders<NotificationConfiguration>.Filter.Eq(c => c.Name, name))
                .FirstOrDefaultAsync();

        private static async Task<NotificationPropagationOutcome> ApplyUpsertAsync(IMongoDatabase database, NotificationConfiguration source, bool keepScope)
        {
            var (kv, _) = await ReadKeyValueAsync(database, source.Name);
            var legacyExists = await LegacyExistsAsync(database);
            var legacy = legacyExists ? await ReadLegacyAsync(database, source.Name) : null;

            // A tenant's own config with this name wins: it is never overwritten or adopted here.
            if ((kv is not null && !kv.IsBuiltIn) || (legacy is not null && !legacy.IsBuiltIn))
            {
                return NotificationPropagationOutcome.Conflict;
            }

            var existing = kv ?? legacy;
            var copy = Clone(source);
            KeepTenantFields(copy, existing, keepScope);

            if (legacyExists)
            {
                var filter = legacy is not null
                    ? Builders<NotificationConfiguration>.Filter.Eq(c => c.ItemId, legacy.ItemId)
                    : Builders<NotificationConfiguration>.Filter.Eq(c => c.ItemId, copy.ItemId);
                await database.GetCollection<NotificationConfiguration>(LegacyCollectionName)
                    .ReplaceOneAsync(filter, copy, new ReplaceOptions { IsUpsert = true });
            }

            await WriteKeyValueAsync(database, copy);

            return existing is null ? NotificationPropagationOutcome.Inserted : NotificationPropagationOutcome.Updated;
        }

        /// <summary>
        /// App and Both built-ins go to the tenants. Console ones, and dropped names, stay out: console users live in
        /// the root tenant. This reads the root's Scope only; a tenant copy keeps its own Scope (see <c>KeepTenantFields</c>).
        /// </summary>
        public static bool IsCopiedToTenants(NotificationConfiguration source) =>
            source.Scope != NotificationScope.Console && !RetiredNotificationNames.Contains(source.Name);

        /// <summary>
        /// What the tenant set stays: Scope (Send to), Audience, IsDisabled, channels (live, push, inbox), push message
        /// and rate limit. A new copy starts with the root's Scope, without the root tenant's own Audience, and enabled.
        /// A tenant without a push message, or a locked (personal) notice whose message is fixed, takes the root's.
        /// <paramref name="keepScope"/> is false for the seed database, which follows the root's Scope.
        /// </summary>
        private static void KeepTenantFields(NotificationConfiguration copy, NotificationConfiguration? existing, bool keepScope)
        {
            copy.Audience = existing?.Audience;
            copy.IsDisabled = existing?.IsDisabled ?? false;

            if (existing is null)
            {
                return;
            }

            copy.ItemId = existing.ItemId;
            copy.CreatedDate = existing.CreatedDate;
            copy.CreatedBy = existing.CreatedBy;
            if (keepScope)
            {
                copy.Scope = existing.Scope;
            }

            copy.LiveEnabled = existing.LiveEnabled;
            copy.PushEnabled = existing.PushEnabled;
            copy.EnablePersistence = existing.EnablePersistence;
            copy.RateLimitPerMinute = existing.RateLimitPerMinute;

            if (existing.PushTemplate is not null && !copy.AudienceLocked)
            {
                copy.PushTemplate = existing.PushTemplate;
            }
        }

        private static async Task<NotificationPropagationOutcome> ApplyDeleteAsync(IMongoDatabase database, string name)
        {
            var (kv, _) = await ReadKeyValueAsync(database, name);
            var legacyExists = await LegacyExistsAsync(database);
            var legacy = legacyExists ? await ReadLegacyAsync(database, name) : null;

            if ((kv is not null && !kv.IsBuiltIn) || (legacy is not null && !legacy.IsBuiltIn))
            {
                return NotificationPropagationOutcome.Conflict;
            }

            if (kv is null && legacy is null)
            {
                return NotificationPropagationOutcome.NotPresent;
            }

            if (legacy is not null)
            {
                await database.GetCollection<NotificationConfiguration>(LegacyCollectionName)
                    .DeleteOneAsync(Builders<NotificationConfiguration>.Filter.Eq(c => c.ItemId, legacy.ItemId));
            }

            if (kv is not null)
            {
                await database.GetCollection<KeyValueEntry>(KeyValueCollectionName)
                    .DeleteManyAsync(Builders<KeyValueEntry>.Filter.Eq(e => e.Key, KeyFor(name)));
            }

            return NotificationPropagationOutcome.Deleted;
        }

        /// <summary>Same document shape and upsert as <c>MongoKeyValueStore.SetAsync</c>.</summary>
        private static async Task WriteKeyValueAsync(IMongoDatabase database, NotificationConfiguration value)
        {
            var collection = database.GetCollection<KeyValueEntry>(KeyValueCollectionName);
            var key = KeyFor(value.Name);
            var now = DateTime.UtcNow;
            var userId = string.IsNullOrWhiteSpace(value.LastUpdatedBy) ? null : value.LastUpdatedBy;
            var bsonValue = value.ToBsonDocument();

            var filter = Builders<KeyValueEntry>.Filter.Eq(e => e.Key, key);
            var update = Builders<KeyValueEntry>.Update
                .SetOnInsert(e => e.ItemId, ObjectId.GenerateNewId().ToString())
                .SetOnInsert(e => e.Key, key)
                .SetOnInsert(e => e.CreatedDate, now)
                .SetOnInsert(e => e.CreatedBy, userId)
                .SetOnInsert(e => e.OrganizationId, "default")
                .SetOnInsert(e => e.Tags, new List<string>())
                .Set(e => e.Value, bsonValue)
                .Set(e => e.LastUpdatedDate, now)
                .Set(e => e.LastUpdatedBy, userId);

            try
            {
                await collection.UpdateOneAsync(filter, update, new UpdateOptions { IsUpsert = true });
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                // A database that still carries the old unique Key index, or an insert/insert race.
                await collection.UpdateOneAsync(filter, Builders<KeyValueEntry>.Update
                    .Set(e => e.Value, bsonValue)
                    .Set(e => e.LastUpdatedDate, now)
                    .Set(e => e.LastUpdatedBy, userId));
            }
        }

        private static NotificationConfiguration Clone(NotificationConfiguration source) =>
            BsonSerializer.Deserialize<NotificationConfiguration>(source.ToBsonDocument());
    }
}
