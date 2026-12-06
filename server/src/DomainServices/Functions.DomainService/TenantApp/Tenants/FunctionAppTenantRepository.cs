using Blocks.Genesis;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Tenants
{
    /// <summary>Data access of <see cref="FunctionAppTenantEntity"/> (root database).</summary>
    public interface IFunctionAppTenantRepository
    {
        Task<FunctionAppTenantEntity?> GetAsync(string tenantId, CancellationToken cancellationToken = default);

        /// <summary>Raises the version with nothing else changed (a project change that shows in the snapshot).</summary>
        Task<FunctionAppTenantEntity> BumpVersionAsync(string tenantId, CancellationToken cancellationToken = default);

        /// <summary>The ids of every tenant with a function app record (the snapshot backfill).</summary>
        Task<IReadOnlyList<string>> ListTenantIdsAsync(CancellationToken cancellationToken = default);

        /// <summary>Applies the given settings (null = unchanged) and raises the version.</summary>
        Task<FunctionAppTenantEntity> UpdateSettingsAsync(string tenantId, FunctionAppSettingsChange change, string? actor, CancellationToken cancellationToken = default);

        /// <summary>
        /// Replaces ctx.config when the stored version is still <paramref name="expectedVersion"/> (0 = no record yet)
        /// and raises the version; null when another change won (compare-and-swap).
        /// </summary>
        Task<FunctionAppTenantEntity?> ReplaceConfigAsync(string tenantId, Dictionary<string, string> config, long expectedVersion, string? actor, CancellationToken cancellationToken = default);

        /// <summary>Records the login names and raises the version (a rotation must look newer to the pods).</summary>
        Task<FunctionAppTenantEntity> SetLoginsAsync(string tenantId, string redisUser, string? mongoUser, string? mongoDatabase, CancellationToken cancellationToken = default);

        /// <summary>Stores the plan and raises the version (the snapshot must look newer to the service).</summary>
        Task<FunctionAppTenantEntity> SetPlanAsync(string tenantId, FunctionAppPlan plan, string? actor, CancellationToken cancellationToken = default);

        /// <summary>Records the commit now live; the one live before becomes the previous commit.</summary>
        Task SetDeployedAsync(string tenantId, string commitId, CancellationToken cancellationToken = default);

        /// <summary>After a rollback: the previous commit is live again.</summary>
        Task SwapToPreviousAsync(string tenantId, CancellationToken cancellationToken = default);
    }

    /// <summary>A settings change; null fields stay as they are.</summary>
    public sealed record FunctionAppSettingsChange(
        IReadOnlyDictionary<string, string>? Config = null,
        IReadOnlyList<string>? SecretNames = null,
        IReadOnlyList<string>? PausedFunctions = null,
        bool? WebSocketsEnabled = null,
        bool? WorkflowStepEnabled = null);

    /// <inheritdoc cref="IFunctionAppTenantRepository"/>
    public sealed class FunctionAppTenantRepository : IFunctionAppTenantRepository
    {
        private const int DuplicateKey = 11000;
        private readonly IDbContextProvider _db;
        private int _indexed;

        public FunctionAppTenantRepository(IDbContextProvider db)
        {
            _db = db;
        }

        private IMongoCollection<FunctionAppTenantEntity> Collection()
            => _db.GetCollection<FunctionAppTenantEntity>(FunctionAppConstants.TenantsCollection);

        private async Task EnsureIndexesAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _indexed, 1) == 1) return;
            var keys = Builders<FunctionAppTenantEntity>.IndexKeys;
            await Collection().Indexes.CreateOneAsync(
                new CreateIndexModel<FunctionAppTenantEntity>(keys.Ascending(t => t.Namespace), new CreateIndexOptions { Unique = true }),
                cancellationToken: cancellationToken);
        }

        public async Task<FunctionAppTenantEntity?> GetAsync(string tenantId, CancellationToken cancellationToken = default)
            => await Collection().Find(t => t.TenantId == tenantId).FirstOrDefaultAsync(cancellationToken);

        public async Task<IReadOnlyList<string>> ListTenantIdsAsync(CancellationToken cancellationToken = default)
            => await Collection().Find(Builders<FunctionAppTenantEntity>.Filter.Empty)
                .Project(t => t.TenantId).ToListAsync(cancellationToken);

        public Task<FunctionAppTenantEntity> BumpVersionAsync(string tenantId, CancellationToken cancellationToken = default)
            => UpsertAsync(tenantId, Builders<FunctionAppTenantEntity>.Update.Set(t => t.UpdatedBy, "project-change"), cancellationToken);

        public Task<FunctionAppTenantEntity> UpdateSettingsAsync(string tenantId, FunctionAppSettingsChange change, string? actor, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(change);
            var update = Builders<FunctionAppTenantEntity>.Update.Set(t => t.UpdatedBy, actor);
            if (change.Config is not null) update = update.Set(t => t.Config, new Dictionary<string, string>(change.Config, StringComparer.Ordinal));
            if (change.SecretNames is not null) update = update.Set(t => t.SecretNames, [.. change.SecretNames]);
            if (change.PausedFunctions is not null) update = update.Set(t => t.PausedFunctions, [.. change.PausedFunctions]);
            if (change.WebSocketsEnabled is { } webSockets) update = update.Set(t => t.WebSocketsEnabled, webSockets);
            if (change.WorkflowStepEnabled is { } workflowStep) update = update.Set(t => t.WorkflowStepEnabled, workflowStep);
            return UpsertAsync(tenantId, update, cancellationToken);
        }

        public async Task<FunctionAppTenantEntity?> ReplaceConfigAsync(string tenantId, Dictionary<string, string> config, long expectedVersion, string? actor, CancellationToken cancellationToken = default)
        {
            await EnsureIndexesAsync(cancellationToken);
            var update = Builders<FunctionAppTenantEntity>.Update
                .Set(t => t.Config, config)
                .Set(t => t.UpdatedBy, actor)
                .Inc(t => t.Version, 1)
                .Set(t => t.UpdatedAt, DateTime.UtcNow)
                .SetOnInsert(t => t.Namespace, FunctionAppConstants.NamespaceOf(tenantId));
            var options = new FindOneAndUpdateOptions<FunctionAppTenantEntity> { IsUpsert = expectedVersion == 0, ReturnDocument = ReturnDocument.After };
            try
            {
                return await Collection().FindOneAndUpdateAsync<FunctionAppTenantEntity>(
                    t => t.TenantId == tenantId && t.Version == expectedVersion, update, options, cancellationToken);
            }
            catch (MongoCommandException ex) when (ex.Code == DuplicateKey)
            {
                // The record was created meanwhile: the insert of the upsert lost.
                return null;
            }
        }

        public Task<FunctionAppTenantEntity> SetLoginsAsync(string tenantId, string redisUser, string? mongoUser, string? mongoDatabase, CancellationToken cancellationToken = default)
            => UpsertAsync(tenantId, Builders<FunctionAppTenantEntity>.Update
                .Set(t => t.RedisUser, redisUser)
                .Set(t => t.MongoUser, mongoUser)
                .Set(t => t.MongoDatabase, mongoDatabase)
                .Set(t => t.LoginsIssuedAt, DateTime.UtcNow), cancellationToken);

        public Task<FunctionAppTenantEntity> SetPlanAsync(string tenantId, FunctionAppPlan plan, string? actor, CancellationToken cancellationToken = default)
            => UpsertAsync(tenantId, Builders<FunctionAppTenantEntity>.Update.Set(t => t.Plan, plan).Set(t => t.UpdatedBy, actor), cancellationToken);

        public async Task SetDeployedAsync(string tenantId, string commitId, CancellationToken cancellationToken = default)
        {
            var current = await GetAsync(tenantId, cancellationToken);
            if (current?.DeployedCommitId == commitId) return;
            await UpsertAsync(tenantId, Builders<FunctionAppTenantEntity>.Update
                .Set(t => t.PreviousCommitId, current?.DeployedCommitId)
                .Set(t => t.DeployedCommitId, commitId), cancellationToken);
        }

        public async Task SwapToPreviousAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            var current = await GetAsync(tenantId, cancellationToken);
            if (current?.PreviousCommitId is null) return;
            await UpsertAsync(tenantId, Builders<FunctionAppTenantEntity>.Update
                .Set(t => t.PreviousCommitId, current.DeployedCommitId)
                .Set(t => t.DeployedCommitId, current.PreviousCommitId), cancellationToken);
        }

        private async Task<FunctionAppTenantEntity> UpsertAsync(
            string tenantId, UpdateDefinition<FunctionAppTenantEntity> update, CancellationToken cancellationToken)
        {
            await EnsureIndexesAsync(cancellationToken);
            var full = update
                .Inc(t => t.Version, 1)
                .Set(t => t.UpdatedAt, DateTime.UtcNow)
                .SetOnInsert(t => t.Namespace, FunctionAppConstants.NamespaceOf(tenantId));
            var options = new FindOneAndUpdateOptions<FunctionAppTenantEntity> { IsUpsert = true, ReturnDocument = ReturnDocument.After };
            return await Collection().FindOneAndUpdateAsync<FunctionAppTenantEntity>(t => t.TenantId == tenantId, full, options, cancellationToken);
        }
    }
}
