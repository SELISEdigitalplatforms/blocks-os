using Blocks.Genesis;
using Functions.DomainService.TenantApp.Tenants;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Transfer
{
    /// <summary>The name of a project and the Function App record of this project (read only).</summary>
    public interface IProjectDirectoryRepository
    {
        /// <summary>The name of an enabled project, or null when it does not exist or is disabled.</summary>
        Task<string?> GetNameAsync(string projectId, CancellationToken cancellationToken = default);

        /// <summary>The Function App record of <paramref name="projectId"/> (its own database), or null.</summary>
        Task<FunctionAppTenantEntity?> GetFunctionAppAsync(string projectId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IProjectDirectoryRepository"/>
    public sealed class ProjectDirectoryRepository(IDbContextProvider db, IBlocksSecret secret) : IProjectDirectoryRepository
    {
        private const string TenantsCollection = "Tenants";
        private const string TenantIdField = "TenantId";
        private const string IsDisabledField = "IsDisabled";
        private const string NameField = "Name";

        private IMongoDatabase Root() => db.GetDatabase(secret.DatabaseConnectionString, secret.RootDatabaseName);

        public async Task<string?> GetNameAsync(string projectId, CancellationToken cancellationToken = default)
        {
            var filter = Builders<BsonDocument>.Filter.Eq(TenantIdField, projectId) & Builders<BsonDocument>.Filter.Eq(IsDisabledField, false);
            var row = await Root().GetCollection<BsonDocument>(TenantsCollection).Find(filter)
                .Project(Builders<BsonDocument>.Projection.Include(NameField)).FirstOrDefaultAsync(cancellationToken);
            return row is null ? null : TextOf(row, NameField);
        }

        public async Task<FunctionAppTenantEntity?> GetFunctionAppAsync(string projectId, CancellationToken cancellationToken = default)
            => await db.GetCollection<FunctionAppTenantEntity>(projectId, FunctionAppConstants.TenantsCollection)
                .Find(t => t.TenantId == projectId).FirstOrDefaultAsync(cancellationToken);

        private static string TextOf(BsonDocument document, string field)
            => document.TryGetValue(field, out var value) && value.IsString ? value.AsString : string.Empty;
    }
}
