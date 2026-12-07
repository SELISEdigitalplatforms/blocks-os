using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Access
{
    /// <summary>
    /// The project's IAM <c>Permissions</c>, <c>Organizations</c> and role counts (project database), for the permissions
    /// of functions. Writes the same document blocks-iam writes; never deletes.
    /// </summary>
    public interface IFunctionPermissionRepository
    {
        /// <summary><c>default</c> and every organization of the project (disabled ones too, as IAM's propagation does).</summary>
        Task<IReadOnlyList<string>> GetOrganizationIdsAsync(string tenantId, CancellationToken cancellationToken = default);

        /// <summary>Every organization's copy of <paramref name="resource"/>, archived ones too.</summary>
        Task<IReadOnlyList<Permission>> GetByResourceAsync(string tenantId, string resource, CancellationToken cancellationToken = default);

        /// <summary>Inserts the copy when its organization has none for the resource; false when one exists (or a parallel save won).</summary>
        Task<bool> InsertIfMissingAsync(string tenantId, Permission permission, CancellationToken cancellationToken = default);

        /// <summary>Archives or restores every function-app copy of the resource; Roles stay as they are. Returns how many changed.</summary>
        Task<long> SetArchivedAsync(string tenantId, string resource, bool archived, string? userId, CancellationToken cancellationToken = default);

        /// <summary>Resources of the function-app permissions that are not archived.</summary>
        Task<IReadOnlyList<string>> GetActiveResourcesAsync(string tenantId, CancellationToken cancellationToken = default);

        /// <summary>IAM <c>UpdateRolesCountAsync</c>: a role's Count = permissions of its organization that name it and are not archived.</summary>
        Task RefreshRoleCountAsync(string tenantId, string slug, string organizationId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionPermissionRepository"/>
    public sealed class FunctionPermissionRepository(IDbContextProvider db) : IFunctionPermissionRepository
    {
        private const int DuplicateKey = 11000;

        private IMongoCollection<Permission> Permissions(string tenantId) => db.GetCollection<Permission>(tenantId, FunctionAccessCatalog.PermissionsCollection);

        private static FilterDefinition<Permission> FunctionApp(string resource)
            => Builders<Permission>.Filter.Eq(p => p.Resource, resource) & Builders<Permission>.Filter.AnyEq(p => p.Tags, FunctionAccessCatalog.Tag);

        public async Task<IReadOnlyList<string>> GetOrganizationIdsAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            var ids = await db.GetCollection<BsonDocument>(tenantId, FunctionAccessCatalog.OrganizationsCollection)
                .Find(FilterDefinition<BsonDocument>.Empty)
                .Project(Builders<BsonDocument>.Projection.Include("_id"))
                .ToListAsync(cancellationToken);
            var organizations = ids.Select(d => d["_id"]).Where(v => v.IsString).Select(v => v.AsString);
            return [.. new[] { FunctionAccessCatalog.DefaultOrganization }.Concat(organizations).Where(FunctionAccessCatalog.IsSafeOrganizationId).Distinct(StringComparer.Ordinal)];
        }

        public async Task<IReadOnlyList<Permission>> GetByResourceAsync(string tenantId, string resource, CancellationToken cancellationToken = default)
            => await Permissions(tenantId).Find(p => p.Resource == resource).ToListAsync(cancellationToken);

        public async Task<bool> InsertIfMissingAsync(string tenantId, Permission permission, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(permission);
            var filter = Builders<Permission>.Filter.Eq(p => p.Resource, permission.Resource)
                & Builders<Permission>.Filter.Eq(p => p.OrganizationId, permission.OrganizationId);
            var update = Builders<Permission>.Update.Combine(
                permission.ToBsonDocument().Elements.Select(e => Builders<Permission>.Update.SetOnInsert(e.Name, e.Value)));
            try
            {
                var result = await Permissions(tenantId).UpdateOneAsync(filter, update, new UpdateOptions { IsUpsert = true }, cancellationToken);
                return result.UpsertedId is not null;
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Code == DuplicateKey)
            {
                return false;
            }
        }

        public async Task<long> SetArchivedAsync(string tenantId, string resource, bool archived, string? userId, CancellationToken cancellationToken = default)
        {
            var filter = FunctionApp(resource) & Builders<Permission>.Filter.Ne(p => p.IsArchived, archived);
            var update = Builders<Permission>.Update
                .Set(p => p.IsArchived, archived)
                .Set(p => p.LastUpdatedDate, DateTime.UtcNow)
                .Set(p => p.LastUpdatedBy, userId);
            var result = await Permissions(tenantId).UpdateManyAsync(filter, update, cancellationToken: cancellationToken);
            return result.ModifiedCount;
        }

        public async Task<IReadOnlyList<string>> GetActiveResourcesAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            var filter = Builders<Permission>.Filter.AnyEq(p => p.Tags, FunctionAccessCatalog.Tag) & Builders<Permission>.Filter.Ne(p => p.IsArchived, true);
            var cursor = await Permissions(tenantId).DistinctAsync(p => p.Resource, filter, cancellationToken: cancellationToken);
            return await cursor.ToListAsync(cancellationToken);
        }

        public async Task RefreshRoleCountAsync(string tenantId, string slug, string organizationId, CancellationToken cancellationToken = default)
        {
            var count = await Permissions(tenantId).CountDocumentsAsync(
                Builders<Permission>.Filter.AnyEq(p => p.Roles, slug)
                & Builders<Permission>.Filter.Eq(p => p.OrganizationId, organizationId)
                & Builders<Permission>.Filter.Ne(p => p.IsArchived, true),
                cancellationToken: cancellationToken);
            await db.GetCollection<Role>(tenantId, FunctionAccessCatalog.RolesCollection).UpdateOneAsync(
                r => r.Slug == slug && r.OrganizationId == organizationId,
                Builders<Role>.Update.Set(r => r.Count, count),
                cancellationToken: cancellationToken);
        }
    }
}
