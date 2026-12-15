using Blocks.Genesis;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>The package-lock.json the next build installs from (tenant database; the Function BE reads it when it builds).</summary>
    [BsonIgnoreExtraElements]
    public sealed class FunctionAppLockfileEntity
    {
        [BsonId] public string TenantId { get; set; } = string.Empty;
        public string Lockfile { get; set; } = string.Empty;
        public string? BuildId { get; set; }
        public DateTime UpdatedAt { get; set; }
    }

    /// <summary>Data access of <see cref="FunctionAppLockfileEntity"/>.</summary>
    public interface IFunctionAppLockfileRepository
    {
        Task<string?> GetAsync(string tenantId, CancellationToken cancellationToken = default);
        Task SetAsync(string tenantId, string lockfile, string? buildId, CancellationToken cancellationToken = default);

        /// <summary>Stores <paramref name="lockfile"/> only while the stored one is still <paramref name="expected"/> (null: none stored); false otherwise.</summary>
        Task<bool> ReplaceAsync(string tenantId, string? expected, string lockfile, CancellationToken cancellationToken = default);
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
