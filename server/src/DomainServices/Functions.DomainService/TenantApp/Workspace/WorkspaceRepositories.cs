using System.Security.Cryptography;
using System.Text;
using Blocks.Genesis;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>File contents by hash (tenant database).</summary>
    public interface IWorkspaceBlobRepository
    {
        /// <summary>Stores the content once and returns its SHA-256 (hex).</summary>
        Task<string> PutAsync(string tenantId, string content, CancellationToken cancellationToken = default);

        /// <summary>Contents by hash; missing hashes are left out.</summary>
        Task<IReadOnlyDictionary<string, string>> GetManyAsync(string tenantId, IEnumerable<string> hashes, CancellationToken cancellationToken = default);
    }

    /// <summary>Commits and the head (tenant database).</summary>
    public interface IWorkspaceCommitRepository
    {
        Task<WorkspaceHeadEntity?> GetHeadAsync(string tenantId, CancellationToken cancellationToken = default);
        Task<WorkspaceCommitEntity?> GetAsync(string tenantId, string commitId, CancellationToken cancellationToken = default);
        Task InsertAsync(WorkspaceCommitEntity commit, CancellationToken cancellationToken = default);
        Task DeleteAsync(string tenantId, string commitId, CancellationToken cancellationToken = default);

        /// <summary>Moves the head when it is still at <paramref name="expectedVersion"/> (0 = no head yet); false when another commit won.</summary>
        Task<bool> MoveHeadAsync(string tenantId, string commitId, long expectedVersion, CancellationToken cancellationToken = default);

        Task<(IReadOnlyList<WorkspaceCommitEntity> Items, long Total)> GetHistoryAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default);

        /// <summary>The newest <paramref name="limit"/> commits, each with only the entry of <paramref name="path"/> in Files (empty when absent).</summary>
        Task<IReadOnlyList<WorkspaceCommitEntity>> GetWithPathAsync(string tenantId, string path, int limit, CancellationToken cancellationToken = default);

        /// <summary>How many commits were made up to <paramref name="createdAt"/> (inclusive): the version number the console shows.</summary>
        Task<long> CountUpToAsync(string tenantId, DateTime createdAt, CancellationToken cancellationToken = default);
    }

    /// <summary>Working copies (tenant database).</summary>
    public interface IWorkingCopyRepository
    {
        Task<WorkingCopyEntity?> GetAsync(string tenantId, string userId, CancellationToken cancellationToken = default);

        /// <summary>The files of every user's working copy of the tenant (paths and hashes only).</summary>
        Task<IReadOnlyList<IReadOnlyList<WorkspaceFileRef>>> GetAllFilesAsync(string tenantId, CancellationToken cancellationToken = default);

        /// <summary>Saves when the stored version is still <paramref name="expectedVersion"/> (0 = none stored); false when another save won.</summary>
        Task<bool> SaveAsync(WorkingCopyEntity copy, long expectedVersion, CancellationToken cancellationToken = default);

        Task DeleteAsync(string tenantId, string userId, CancellationToken cancellationToken = default);

        /// <summary>Deletes when the stored version is still <paramref name="expectedVersion"/>; false when it changed or is gone.</summary>
        Task<bool> DeleteIfVersionAsync(string tenantId, string userId, long expectedVersion, CancellationToken cancellationToken = default);
    }

    internal static class WorkspaceIds
    {
        public const int DuplicateKey = 11000;
        public static string Blob(string tenantId, string hash) => $"{tenantId}:{hash}";
        public static string Head(string tenantId) => $"{tenantId}:main";
        public static string WorkingCopy(string tenantId, string userId) => $"{tenantId}:{userId}";
        public static string HashOf(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
    }

    /// <inheritdoc cref="IWorkspaceBlobRepository"/>
    public sealed class WorkspaceBlobRepository(IDbContextProvider db) : IWorkspaceBlobRepository
    {
        private IMongoCollection<WorkspaceBlobEntity> Collection(string tenantId) => db.GetCollection<WorkspaceBlobEntity>(tenantId, FunctionAppConstants.BlobsCollection);

        public async Task<string> PutAsync(string tenantId, string content, CancellationToken cancellationToken = default)
        {
            var hash = WorkspaceIds.HashOf(content);
            var id = WorkspaceIds.Blob(tenantId, hash);
            try
            {
                await Collection(tenantId).InsertOneAsync(
                    new WorkspaceBlobEntity { Id = id, TenantId = tenantId, Hash = hash, Content = content, CreatedAt = DateTime.UtcNow },
                    cancellationToken: cancellationToken);
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Code == WorkspaceIds.DuplicateKey)
            {
                // Same hash = same content: already stored.
            }
            return hash;
        }

        public async Task<IReadOnlyDictionary<string, string>> GetManyAsync(string tenantId, IEnumerable<string> hashes, CancellationToken cancellationToken = default)
        {
            var ids = hashes.Distinct(StringComparer.Ordinal).Select(h => WorkspaceIds.Blob(tenantId, h)).ToList();
            if (ids.Count == 0) return new Dictionary<string, string>(StringComparer.Ordinal);
            var blobs = await Collection(tenantId).Find(b => b.TenantId == tenantId && ids.Contains(b.Id)).ToListAsync(cancellationToken);
            return blobs.ToDictionary(b => b.Hash, b => b.Content, StringComparer.Ordinal);
        }
    }

    /// <inheritdoc cref="IWorkspaceCommitRepository"/>
    public sealed class WorkspaceCommitRepository(IDbContextProvider db, ILogger<WorkspaceCommitRepository>? logger = null) : IWorkspaceCommitRepository
    {
        private readonly TenantIndexGate _indexes = new(logger);

        private async Task<IMongoCollection<WorkspaceCommitEntity>> CommitsAsync(string tenantId, CancellationToken cancellationToken)
        {
            var collection = db.GetCollection<WorkspaceCommitEntity>(tenantId, FunctionAppConstants.CommitsCollection);
            await _indexes.EnsureAsync(tenantId, () => collection.Indexes.CreateManyAsync(WorkspaceIndexes.Commits), cancellationToken);
            return collection;
        }

        private IMongoCollection<WorkspaceHeadEntity> Heads(string tenantId) => db.GetCollection<WorkspaceHeadEntity>(tenantId, FunctionAppConstants.HeadsCollection);

        public async Task<WorkspaceHeadEntity?> GetHeadAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            var id = WorkspaceIds.Head(tenantId);
            return await Heads(tenantId).Find(h => h.Id == id).FirstOrDefaultAsync(cancellationToken);
        }

        public async Task<WorkspaceCommitEntity?> GetAsync(string tenantId, string commitId, CancellationToken cancellationToken = default)
            => await (await CommitsAsync(tenantId, cancellationToken)).Find(c => c.TenantId == tenantId && c.Id == commitId).FirstOrDefaultAsync(cancellationToken);

        public async Task InsertAsync(WorkspaceCommitEntity commit, CancellationToken cancellationToken = default)
            => await (await CommitsAsync(commit.TenantId, cancellationToken)).InsertOneAsync(commit, cancellationToken: cancellationToken);

        public async Task DeleteAsync(string tenantId, string commitId, CancellationToken cancellationToken = default)
            => await (await CommitsAsync(tenantId, cancellationToken)).DeleteOneAsync(c => c.TenantId == tenantId && c.Id == commitId, cancellationToken);

        public async Task<bool> MoveHeadAsync(string tenantId, string commitId, long expectedVersion, CancellationToken cancellationToken = default)
        {
            var id = WorkspaceIds.Head(tenantId);
            if (expectedVersion == 0)
            {
                try
                {
                    await Heads(tenantId).InsertOneAsync(
                        new WorkspaceHeadEntity { Id = id, TenantId = tenantId, CommitId = commitId, Version = 1, UpdatedAt = DateTime.UtcNow },
                        cancellationToken: cancellationToken);
                    return true;
                }
                catch (MongoWriteException ex) when (ex.WriteError?.Code == WorkspaceIds.DuplicateKey)
                {
                    return false;
                }
            }

            var result = await Heads(tenantId).UpdateOneAsync(
                h => h.Id == id && h.Version == expectedVersion,
                Builders<WorkspaceHeadEntity>.Update.Set(h => h.CommitId, commitId).Inc(h => h.Version, 1).Set(h => h.UpdatedAt, DateTime.UtcNow),
                cancellationToken: cancellationToken);
            return result.ModifiedCount == 1;
        }

        public async Task<(IReadOnlyList<WorkspaceCommitEntity> Items, long Total)> GetHistoryAsync(string tenantId, int page, int size, CancellationToken cancellationToken = default)
        {
            var filter = Builders<WorkspaceCommitEntity>.Filter.Eq(c => c.TenantId, tenantId);
            var commits = await CommitsAsync(tenantId, cancellationToken);
            var total = await commits.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
            var items = await commits.Find(filter)
                .Project<WorkspaceCommitEntity>(HistoryProjection.Value)
                .SortByDescending(c => c.CreatedAt).Skip(page * size).Limit(size).ToListAsync(cancellationToken);
            return (items, total);
        }

        /// <summary>A commit without its file list, but with the file count (a history row shows "N files").</summary>
        private static readonly Lazy<ProjectionDefinition<WorkspaceCommitEntity>> HistoryProjection = new(() =>
        {
            var map = BsonClassMap.LookupClassMap(typeof(WorkspaceCommitEntity));
            var files = "$" + map.GetMemberMap(nameof(WorkspaceCommitEntity.Files)).ElementName;
            var count = new BsonDocument(map.GetMemberMap(nameof(WorkspaceCommitEntity.FileCount)).ElementName,
                new BsonDocument("$size", new BsonDocument("$ifNull", new BsonArray { files, new BsonArray() })));
            return Builders<WorkspaceCommitEntity>.Projection.Combine(
                Builders<WorkspaceCommitEntity>.Projection.Include(c => c.TenantId).Include(c => c.ParentId).Include(c => c.MergeBaseId)
                    .Include(c => c.AuthorId).Include(c => c.AuthorEmail).Include(c => c.Message).Include(c => c.CreatedAt),
                count);
        });

        public async Task<IReadOnlyList<WorkspaceCommitEntity>> GetWithPathAsync(string tenantId, string path, int limit, CancellationToken cancellationToken = default)
            => await (await CommitsAsync(tenantId, cancellationToken)).Find(c => c.TenantId == tenantId)
                .Project<WorkspaceCommitEntity>(Builders<WorkspaceCommitEntity>.Projection.ElemMatch(c => c.Files, f => f.Path == path)
                    .Include(c => c.TenantId).Include(c => c.ParentId).Include(c => c.MergeBaseId).Include(c => c.AuthorId)
                    .Include(c => c.AuthorEmail).Include(c => c.Message).Include(c => c.CreatedAt))
                .SortByDescending(c => c.CreatedAt).Limit(limit).ToListAsync(cancellationToken);

        public async Task<long> CountUpToAsync(string tenantId, DateTime createdAt, CancellationToken cancellationToken = default)
            => await (await CommitsAsync(tenantId, cancellationToken)).CountDocumentsAsync(c => c.TenantId == tenantId && c.CreatedAt <= createdAt, cancellationToken: cancellationToken);
    }

    /// <inheritdoc cref="IWorkingCopyRepository"/>
    public sealed class WorkingCopyRepository(IDbContextProvider db, ILogger<WorkingCopyRepository>? logger = null) : IWorkingCopyRepository
    {
        private readonly TenantIndexGate _indexes = new(logger);

        private async Task<IMongoCollection<WorkingCopyEntity>> CollectionAsync(string tenantId, CancellationToken cancellationToken)
        {
            var collection = db.GetCollection<WorkingCopyEntity>(tenantId, FunctionAppConstants.WorkingCopiesCollection);
            await _indexes.EnsureAsync(tenantId, () => collection.Indexes.CreateManyAsync(WorkspaceIndexes.WorkingCopies), cancellationToken);
            return collection;
        }

        public async Task<WorkingCopyEntity?> GetAsync(string tenantId, string userId, CancellationToken cancellationToken = default)
        {
            var id = WorkspaceIds.WorkingCopy(tenantId, userId);
            return await (await CollectionAsync(tenantId, cancellationToken)).Find(w => w.Id == id).FirstOrDefaultAsync(cancellationToken);
        }

        public async Task<IReadOnlyList<IReadOnlyList<WorkspaceFileRef>>> GetAllFilesAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            var copies = await (await CollectionAsync(tenantId, cancellationToken)).Find(w => w.TenantId == tenantId)
                .Project(w => w.Files).ToListAsync(cancellationToken);
            return [.. copies.Select(files => (IReadOnlyList<WorkspaceFileRef>)files)];
        }

        public async Task<bool> SaveAsync(WorkingCopyEntity copy, long expectedVersion, CancellationToken cancellationToken = default)
        {
            copy.Id = WorkspaceIds.WorkingCopy(copy.TenantId, copy.UserId);
            copy.Version = expectedVersion + 1;
            copy.UpdatedAt = DateTime.UtcNow;
            var collection = await CollectionAsync(copy.TenantId, cancellationToken);
            if (expectedVersion == 0)
            {
                try
                {
                    await collection.InsertOneAsync(copy, cancellationToken: cancellationToken);
                    return true;
                }
                catch (MongoWriteException ex) when (ex.WriteError?.Code == WorkspaceIds.DuplicateKey)
                {
                    return false;
                }
            }

            var result = await collection.ReplaceOneAsync(w => w.Id == copy.Id && w.Version == expectedVersion, copy, cancellationToken: cancellationToken);
            return result.ModifiedCount == 1;
        }

        public async Task DeleteAsync(string tenantId, string userId, CancellationToken cancellationToken = default)
        {
            var id = WorkspaceIds.WorkingCopy(tenantId, userId);
            await (await CollectionAsync(tenantId, cancellationToken)).DeleteOneAsync(w => w.Id == id, cancellationToken);
        }

        public async Task<bool> DeleteIfVersionAsync(string tenantId, string userId, long expectedVersion, CancellationToken cancellationToken = default)
        {
            var id = WorkspaceIds.WorkingCopy(tenantId, userId);
            var result = await (await CollectionAsync(tenantId, cancellationToken)).DeleteOneAsync(w => w.Id == id && w.Version == expectedVersion, cancellationToken);
            return result.DeletedCount == 1;
        }
    }
}
