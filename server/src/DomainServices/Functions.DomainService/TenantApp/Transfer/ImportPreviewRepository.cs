using System.Collections.Concurrent;
using Blocks.Genesis;
using Functions.DomainService.TenantApp.Workspace;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Transfer
{
    /// <summary>
    /// An import waiting for the user's review (tenant database). Tied to one user, one project and the draft version it
    /// was made on; the incoming files are stored as blobs (by hash), so the apply reads exactly what was reviewed.
    /// </summary>
    [BsonIgnoreExtraElements]
    public sealed class ImportPreviewEntity
    {
        [BsonId] public string Id { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string UserId { get; set; } = string.Empty;
        public long DraftVersion { get; set; }
        public string SourceKind { get; set; } = string.Empty;
        public string SourceLabel { get; set; } = string.Empty;
        public List<WorkspaceFileRef> Incoming { get; set; } = [];
        public DateTime CreatedAt { get; set; }
        /// <summary>Mongo removes the record after this time (TTL index); reads also refuse it after this time.</summary>
        public DateTime ExpiresAt { get; set; }
    }

    /// <summary>Data access of <see cref="ImportPreviewEntity"/>.</summary>
    public interface IImportPreviewRepository
    {
        Task InsertAsync(ImportPreviewEntity preview, CancellationToken cancellationToken = default);
        Task<ImportPreviewEntity?> GetAsync(string tenantId, string previewId, CancellationToken cancellationToken = default);
        Task DeleteAsync(string tenantId, string previewId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IImportPreviewRepository"/>
    public sealed class ImportPreviewRepository(IDbContextProvider db) : IImportPreviewRepository
    {
        public const string CollectionName = "FunctionImportPreviews";
        private readonly ConcurrentDictionary<string, bool> _indexed = new(StringComparer.Ordinal);

        private IMongoCollection<ImportPreviewEntity> Collection(string tenantId) => db.GetCollection<ImportPreviewEntity>(tenantId, CollectionName);

        public async Task InsertAsync(ImportPreviewEntity preview, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(preview);
            if (_indexed.TryAdd(preview.TenantId, true))
            {
                var ttl = new CreateIndexModel<ImportPreviewEntity>(
                    Builders<ImportPreviewEntity>.IndexKeys.Ascending(p => p.ExpiresAt), new CreateIndexOptions { ExpireAfter = TimeSpan.Zero });
                await Collection(preview.TenantId).Indexes.CreateOneAsync(ttl, cancellationToken: cancellationToken);
            }
            await Collection(preview.TenantId).InsertOneAsync(preview, cancellationToken: cancellationToken);
        }

        public async Task<ImportPreviewEntity?> GetAsync(string tenantId, string previewId, CancellationToken cancellationToken = default)
            => await Collection(tenantId).Find(p => p.Id == previewId && p.TenantId == tenantId).FirstOrDefaultAsync(cancellationToken);

        public Task DeleteAsync(string tenantId, string previewId, CancellationToken cancellationToken = default)
            => Collection(tenantId).DeleteOneAsync(p => p.Id == previewId && p.TenantId == tenantId, cancellationToken);
    }
}
