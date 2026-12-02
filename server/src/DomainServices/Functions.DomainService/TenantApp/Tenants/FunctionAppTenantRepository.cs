using Blocks.Genesis;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Tenants
{
    /// <summary>Data access of <see cref="FunctionAppTenantEntity"/> (root database).</summary>
    public interface IFunctionAppTenantRepository
    {
        Task<FunctionAppTenantEntity?> GetAsync(string tenantId, CancellationToken cancellationToken = default);
        Task<FunctionAppTenantEntity?> GetByNamespaceAsync(string kubernetesNamespace, CancellationToken cancellationToken = default);

        /// <summary>Sets the runtime (creates the document when missing) and raises the version.</summary>
        Task<FunctionAppTenantEntity> SetRuntimeAsync(string tenantId, string runtime, string? actor, CancellationToken cancellationToken = default);

        /// <summary>Applies the given settings (null = unchanged) and raises the version.</summary>
        Task<FunctionAppTenantEntity> UpdateSettingsAsync(string tenantId, FunctionAppSettingsChange change, string? actor, CancellationToken cancellationToken = default);

        /// <summary>Records the login names and raises the version (a rotation must look newer to the pods).</summary>
        Task<FunctionAppTenantEntity> SetLoginsAsync(string tenantId, string redisUser, string? mongoUser, string? mongoDatabase, CancellationToken cancellationToken = default);

        /// <summary>Records the commit now live; the one live before becomes the previous commit.</summary>
        Task SetDeployedAsync(string tenantId, string commitId, CancellationToken cancellationToken = default);

        /// <summary>After a rollback: the previous commit is live again.</summary>
        Task SwapToPreviousAsync(string tenantId, CancellationToken cancellationToken = default);
    }

    /// <summary>A settings change; null fields stay as they are.</summary>
    public sealed record FunctionAppSettingsChange(
        IReadOnlyDictionary<string, string>? Config = null,
        IReadOnlyList<string>? SecretNames = null,
        IReadOnlyList<string>? PausedFunctions = null);

    /// <inheritdoc cref="IFunctionAppTenantRepository"/>
    public sealed class FunctionAppTenantRepository : IFunctionAppTenantRepository
    {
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

        public async Task<FunctionAppTenantEntity?> GetByNamespaceAsync(string kubernetesNamespace, CancellationToken cancellationToken = default)
            => await Collection().Find(t => t.Namespace == kubernetesNamespace).FirstOrDefaultAsync(cancellationToken);

        public Task<FunctionAppTenantEntity> SetRuntimeAsync(string tenantId, string runtime, string? actor, CancellationToken cancellationToken = default)
            => UpsertAsync(tenantId, Builders<FunctionAppTenantEntity>.Update.Set(t => t.Runtime, runtime).Set(t => t.UpdatedBy, actor), cancellationToken);

        public Task<FunctionAppTenantEntity> UpdateSettingsAsync(string tenantId, FunctionAppSettingsChange change, string? actor, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(change);
            var update = Builders<FunctionAppTenantEntity>.Update.Set(t => t.UpdatedBy, actor);
            if (change.Config is not null) update = update.Set(t => t.Config, new Dictionary<string, string>(change.Config, StringComparer.Ordinal));
            if (change.SecretNames is not null) update = update.Set(t => t.SecretNames, [.. change.SecretNames]);
            if (change.PausedFunctions is not null) update = update.Set(t => t.PausedFunctions, [.. change.PausedFunctions]);
            return UpsertAsync(tenantId, update, cancellationToken);
        }

        public Task<FunctionAppTenantEntity> SetLoginsAsync(string tenantId, string redisUser, string? mongoUser, string? mongoDatabase, CancellationToken cancellationToken = default)
            => UpsertAsync(tenantId, Builders<FunctionAppTenantEntity>.Update
                .Set(t => t.RedisUser, redisUser)
                .Set(t => t.MongoUser, mongoUser)
                .Set(t => t.MongoDatabase, mongoDatabase)
                .Set(t => t.LoginsIssuedAt, DateTime.UtcNow), cancellationToken);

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
