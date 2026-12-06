using Blocks.Genesis;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>A deploy or rollback the service reported (root database), made from <c>FunctionDeployFinished</c>: idempotency and audit actor.</summary>
    [BsonIgnoreExtraElements]
    public sealed class FunctionAppDeployEntity
    {
        [BsonId] public string DeployId { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        /// <summary><c>deploy</c> or <c>rollback</c>.</summary>
        public string Kind { get; set; } = "deploy";
        public string? CommitId { get; set; }
        public string? BuildId { get; set; }
        public string? RequestedBy { get; set; }
        public DateTime RequestedAt { get; set; }
        public string Status { get; set; } = "queued";
        public string Stage { get; set; } = "queued";
        public string? ErrorCode { get; set; }
        public DateTime? FinishedAt { get; set; }
        /// <summary>Node.js version of the build (from the service's callback); null for older deploys. A rollback holds the version of the build it returned to.</summary>
        public string? NodeVersion { get; set; }
    }

    /// <summary>The package-lock.json of the tenant's last build (sent with the next build).</summary>
    [BsonIgnoreExtraElements]
    public sealed class FunctionAppLockfileEntity
    {
        [BsonId] public string TenantId { get; set; } = string.Empty;
        public string Lockfile { get; set; } = string.Empty;
        public string? BuildId { get; set; }
        public DateTime UpdatedAt { get; set; }
    }

    public interface IFunctionAppDeployRepository
    {
        /// <summary>The stored record of <paramref name="deploy"/>'s id; <paramref name="deploy"/> is stored first when there is none.</summary>
        Task<FunctionAppDeployEntity> EnsureAsync(FunctionAppDeployEntity deploy, CancellationToken cancellationToken = default);
        Task<FunctionAppDeployEntity?> GetAsync(string deployId, CancellationToken cancellationToken = default);

        /// <summary>Records the end of a deploy; false when it was already recorded (a repeated callback).</summary>
        Task<bool> FinishAsync(string deployId, string status, string stage, string? errorCode, string? nodeVersion, CancellationToken cancellationToken = default);
    }

    public interface IFunctionAppLockfileRepository
    {
        Task<string?> GetAsync(string tenantId, CancellationToken cancellationToken = default);
        Task SetAsync(string tenantId, string lockfile, string? buildId, CancellationToken cancellationToken = default);

        /// <summary>Stores <paramref name="lockfile"/> only while the stored one is still <paramref name="expected"/> (null: none stored); false otherwise.</summary>
        Task<bool> ReplaceAsync(string tenantId, string? expected, string lockfile, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAppDeployRepository"/>
    public sealed class FunctionAppDeployRepository(IDbContextProvider db) : IFunctionAppDeployRepository
    {
        private IMongoCollection<FunctionAppDeployEntity> Collection() => db.GetCollection<FunctionAppDeployEntity>(FunctionAppConstants.DeploysCollection);

        public async Task<FunctionAppDeployEntity> EnsureAsync(FunctionAppDeployEntity deploy, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(deploy);
            var update = Builders<FunctionAppDeployEntity>.Update
                .SetOnInsert(d => d.TenantId, deploy.TenantId)
                .SetOnInsert(d => d.Kind, deploy.Kind)
                .SetOnInsert(d => d.CommitId, deploy.CommitId)
                .SetOnInsert(d => d.BuildId, deploy.BuildId)
                .SetOnInsert(d => d.RequestedBy, deploy.RequestedBy)
                .SetOnInsert(d => d.RequestedAt, deploy.RequestedAt)
                .SetOnInsert(d => d.Status, deploy.Status)
                .SetOnInsert(d => d.Stage, deploy.Stage);
            var options = new FindOneAndUpdateOptions<FunctionAppDeployEntity> { IsUpsert = true, ReturnDocument = ReturnDocument.After };
            try
            {
                return await Collection().FindOneAndUpdateAsync<FunctionAppDeployEntity>(d => d.DeployId == deploy.DeployId, update, options, cancellationToken);
            }
            catch (MongoCommandException ex) when (ex.Code == 11000)
            {
                // Two deliveries at once: the other one inserted it.
                var existing = await GetAsync(deploy.DeployId, cancellationToken);
                if (existing is not null) return existing;
                throw;
            }
        }

        public async Task<FunctionAppDeployEntity?> GetAsync(string deployId, CancellationToken cancellationToken = default)
            => await Collection().Find(d => d.DeployId == deployId).FirstOrDefaultAsync(cancellationToken);

        public async Task<bool> FinishAsync(string deployId, string status, string stage, string? errorCode, string? nodeVersion, CancellationToken cancellationToken = default)
        {
            var result = await Collection().UpdateOneAsync(
                d => d.DeployId == deployId && d.FinishedAt == null,
                Builders<FunctionAppDeployEntity>.Update
                    .Set(d => d.Status, status).Set(d => d.Stage, stage).Set(d => d.ErrorCode, errorCode).Set(d => d.NodeVersion, nodeVersion).Set(d => d.FinishedAt, DateTime.UtcNow),
                cancellationToken: cancellationToken);
            return result.ModifiedCount == 1;
        }
    }

    /// <inheritdoc cref="IFunctionAppLockfileRepository"/>
    public sealed class FunctionAppLockfileRepository(IDbContextProvider db) : IFunctionAppLockfileRepository
    {
        private IMongoCollection<FunctionAppLockfileEntity> Collection(string tenantId) => db.GetCollection<FunctionAppLockfileEntity>(tenantId, FunctionAppConstants.LockfilesCollection);

        public async Task<string?> GetAsync(string tenantId, CancellationToken cancellationToken = default)
            => (await Collection(tenantId).Find(l => l.TenantId == tenantId).FirstOrDefaultAsync(cancellationToken))?.Lockfile;

        public Task SetAsync(string tenantId, string lockfile, string? buildId, CancellationToken cancellationToken = default)
            => Collection(tenantId).ReplaceOneAsync(l => l.TenantId == tenantId,
                new FunctionAppLockfileEntity { TenantId = tenantId, Lockfile = lockfile, BuildId = buildId, UpdatedAt = DateTime.UtcNow },
                new ReplaceOptions { IsUpsert = true }, cancellationToken);

        public async Task<bool> ReplaceAsync(string tenantId, string? expected, string lockfile, CancellationToken cancellationToken = default)
        {
            var entity = new FunctionAppLockfileEntity { TenantId = tenantId, Lockfile = lockfile, BuildId = null, UpdatedAt = DateTime.UtcNow };
            if (expected is null)
            {
                try
                {
                    await Collection(tenantId).InsertOneAsync(entity, cancellationToken: cancellationToken);
                    return true;
                }
                catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
                {
                    // Another writer stored a lockfile first: the caller's view is stale.
                    return false;
                }
            }
            var replaced = await Collection(tenantId).ReplaceOneAsync(l => l.TenantId == tenantId && l.Lockfile == expected, entity, cancellationToken: cancellationToken);
            return replaced.MatchedCount == 1;
        }
    }
}
