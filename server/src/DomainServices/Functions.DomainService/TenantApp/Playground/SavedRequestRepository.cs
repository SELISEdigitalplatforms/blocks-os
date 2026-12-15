using System.Collections.Concurrent;
using Blocks.Genesis;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Playground
{
    /// <summary>Saved Playground folders and requests (tenant database <c>FunctionAppSavedRequests</c>). Data access only.</summary>
    public interface ISavedRequestRepository
    {
        Task<IReadOnlyList<Folder>> ListFoldersAsync(string tenantId, CancellationToken cancellationToken = default);
        Task<IReadOnlyList<SavedRequest>> ListRequestsAsync(string tenantId, CancellationToken cancellationToken = default);
        Task<long> CountFoldersAsync(string tenantId, CancellationToken cancellationToken = default);
        Task<long> CountRequestsAsync(string tenantId, CancellationToken cancellationToken = default);
        Task<Folder?> GetFolderAsync(string tenantId, string folderId, CancellationToken cancellationToken = default);
        Task<SavedRequest?> GetRequestAsync(string tenantId, string requestId, CancellationToken cancellationToken = default);
        Task InsertFolderAsync(Folder folder, CancellationToken cancellationToken = default);
        Task InsertRequestAsync(SavedRequest request, CancellationToken cancellationToken = default);

        /// <summary>Replaces the folder when it is still at <paramref name="expectedVersion"/>; false when it moved or is gone.</summary>
        Task<bool> ReplaceFolderAsync(Folder folder, int expectedVersion, CancellationToken cancellationToken = default);

        /// <summary>Replaces the request when it is still at <paramref name="expectedVersion"/>; false when it moved or is gone.</summary>
        Task<bool> ReplaceRequestAsync(SavedRequest request, int expectedVersion, CancellationToken cancellationToken = default);

        /// <summary>Deletes the folder and its requests when the folder is still at <paramref name="expectedVersion"/>; false otherwise.</summary>
        Task<bool> DeleteFolderAsync(string tenantId, string folderId, int expectedVersion, CancellationToken cancellationToken = default);

        Task<bool> DeleteRequestAsync(string tenantId, string requestId, int expectedVersion, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="ISavedRequestRepository"/>
    public sealed class SavedRequestRepository(IDbContextProvider db) : ISavedRequestRepository
    {
        private readonly ConcurrentDictionary<string, Lazy<Task>> _indexed = new(StringComparer.Ordinal);

        public async Task<IReadOnlyList<Folder>> ListFoldersAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            var folders = await FoldersAsync(tenantId, cancellationToken);
            return await folders.Find(f => f.TenantId == tenantId && f.DocType == SavedDocTypes.Folder).SortBy(f => f.Name).ToListAsync(cancellationToken);
        }

        public async Task<IReadOnlyList<SavedRequest>> ListRequestsAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            var requests = await RequestsAsync(tenantId, cancellationToken);
            return await requests.Find(r => r.TenantId == tenantId && r.DocType == SavedDocTypes.Request).SortBy(r => r.Name).ToListAsync(cancellationToken);
        }

        public async Task<long> CountFoldersAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            var folders = await FoldersAsync(tenantId, cancellationToken);
            return await folders.CountDocumentsAsync(f => f.TenantId == tenantId && f.DocType == SavedDocTypes.Folder, cancellationToken: cancellationToken);
        }

        public async Task<long> CountRequestsAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            var requests = await RequestsAsync(tenantId, cancellationToken);
            return await requests.CountDocumentsAsync(r => r.TenantId == tenantId && r.DocType == SavedDocTypes.Request, cancellationToken: cancellationToken);
        }

        public async Task<Folder?> GetFolderAsync(string tenantId, string folderId, CancellationToken cancellationToken = default)
        {
            var folders = await FoldersAsync(tenantId, cancellationToken);
            return await folders.Find(f => f.Id == folderId && f.TenantId == tenantId && f.DocType == SavedDocTypes.Folder).FirstOrDefaultAsync(cancellationToken);
        }

        public async Task<SavedRequest?> GetRequestAsync(string tenantId, string requestId, CancellationToken cancellationToken = default)
        {
            var requests = await RequestsAsync(tenantId, cancellationToken);
            return await requests.Find(r => r.Id == requestId && r.TenantId == tenantId && r.DocType == SavedDocTypes.Request).FirstOrDefaultAsync(cancellationToken);
        }

        public async Task InsertFolderAsync(Folder folder, CancellationToken cancellationToken = default)
        {
            var folders = await FoldersAsync(folder.TenantId, cancellationToken);
            await folders.InsertOneAsync(folder, cancellationToken: cancellationToken);
        }

        public async Task InsertRequestAsync(SavedRequest request, CancellationToken cancellationToken = default)
        {
            var requests = await RequestsAsync(request.TenantId, cancellationToken);
            await requests.InsertOneAsync(request, cancellationToken: cancellationToken);
        }

        public async Task<bool> ReplaceFolderAsync(Folder folder, int expectedVersion, CancellationToken cancellationToken = default)
        {
            var folders = await FoldersAsync(folder.TenantId, cancellationToken);
            var result = await folders.ReplaceOneAsync(
                f => f.Id == folder.Id && f.TenantId == folder.TenantId && f.Version == expectedVersion, folder, cancellationToken: cancellationToken);
            return result.ModifiedCount == 1;
        }

        public async Task<bool> ReplaceRequestAsync(SavedRequest request, int expectedVersion, CancellationToken cancellationToken = default)
        {
            var requests = await RequestsAsync(request.TenantId, cancellationToken);
            var result = await requests.ReplaceOneAsync(
                r => r.Id == request.Id && r.TenantId == request.TenantId && r.Version == expectedVersion, request, cancellationToken: cancellationToken);
            return result.ModifiedCount == 1;
        }

        public async Task<bool> DeleteFolderAsync(string tenantId, string folderId, int expectedVersion, CancellationToken cancellationToken = default)
        {
            var folders = await FoldersAsync(tenantId, cancellationToken);
            var result = await folders.DeleteOneAsync(f => f.Id == folderId && f.TenantId == tenantId && f.Version == expectedVersion, cancellationToken);
            if (result.DeletedCount != 1) return false;
            var requests = await RequestsAsync(tenantId, cancellationToken);
            await requests.DeleteManyAsync(r => r.TenantId == tenantId && r.DocType == SavedDocTypes.Request && r.FolderId == folderId, cancellationToken);
            return true;
        }

        public async Task<bool> DeleteRequestAsync(string tenantId, string requestId, int expectedVersion, CancellationToken cancellationToken = default)
        {
            var requests = await RequestsAsync(tenantId, cancellationToken);
            var result = await requests.DeleteOneAsync(r => r.Id == requestId && r.TenantId == tenantId && r.Version == expectedVersion, cancellationToken);
            return result.DeletedCount == 1;
        }

        private async Task<IMongoCollection<Folder>> FoldersAsync(string tenantId, CancellationToken cancellationToken)
        {
            await EnsureIndexesAsync(tenantId, cancellationToken);
            return db.GetCollection<Folder>(tenantId, FunctionAppConstants.SavedRequestsCollection);
        }

        private async Task<IMongoCollection<SavedRequest>> RequestsAsync(string tenantId, CancellationToken cancellationToken)
        {
            await EnsureIndexesAsync(tenantId, cancellationToken);
            return db.GetCollection<SavedRequest>(tenantId, FunctionAppConstants.SavedRequestsCollection);
        }

        private async Task EnsureIndexesAsync(string tenantId, CancellationToken cancellationToken)
        {
            var work = _indexed.GetOrAdd(tenantId, _ => new Lazy<Task>(() => CreateIndexesAsync(tenantId)));
            try
            {
                await work.Value.WaitAsync(cancellationToken);
            }
            catch (MongoException)
            {
                // Try again on the next call instead of never.
                _indexed.TryRemove(tenantId, out _);
                throw;
            }
        }

        private async Task CreateIndexesAsync(string tenantId)
        {
            var collection = db.GetCollection<SavedRequest>(tenantId, FunctionAppConstants.SavedRequestsCollection);
            var keys = Builders<SavedRequest>.IndexKeys;
            await collection.Indexes.CreateOneAsync(new CreateIndexModel<SavedRequest>(keys.Ascending(r => r.TenantId).Ascending(r => r.DocType)));
            await collection.Indexes.CreateOneAsync(new CreateIndexModel<SavedRequest>(keys.Ascending(r => r.FolderId)));
        }
    }
}
