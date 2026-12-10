using Blocks.Genesis;
using Functions.DomainService.TenantApp.Tenants;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Transfer
{
    /// <summary>The projects a console user can open, and the Function App state of another project (read only).</summary>
    public interface IProjectDirectoryRepository
    {
        /// <summary>
        /// The enabled projects the user created or is a confirmed member of (root <c>Tenants</c> and <c>ProjectPeoples</c>),
        /// the same rule as the console's project list. A user of a project's own sign-in has no such rows: none.
        /// </summary>
        Task<IReadOnlyList<TransferProjectView>> ListOpenableAsync(string userId, CancellationToken cancellationToken = default);

        /// <summary>The name of an enabled project, or null when it does not exist or is disabled.</summary>
        Task<string?> GetNameAsync(string projectId, CancellationToken cancellationToken = default);

        /// <summary>The Function App record of <paramref name="projectId"/> (its own database), or null.</summary>
        Task<FunctionAppTenantEntity?> GetFunctionAppAsync(string projectId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IProjectDirectoryRepository"/>
    public sealed class ProjectDirectoryRepository(IDbContextProvider db, IBlocksSecret secret) : IProjectDirectoryRepository
    {
        private const string TenantsCollection = "Tenants";
        private const string PeopleCollection = "ProjectPeoples";
        private const string TenantIdField = "TenantId";
        private const string IsDisabledField = "IsDisabled";
        private const string NameField = "Name";
        private const string EnvironmentField = "Environment";
        private const int MaxProjects = 500;

        private IMongoDatabase Root() => db.GetDatabase(secret.DatabaseConnectionString, secret.RootDatabaseName);

        public async Task<IReadOnlyList<TransferProjectView>> ListOpenableAsync(string userId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(userId)) return [];
            var people = Builders<BsonDocument>.Filter;
            var memberFilter = people.Eq("UserId", userId) & people.Or(people.Eq("IsInvitationConfirmed", true), people.Eq("IsCreator", true));
            var memberOf = await Root().GetCollection<BsonDocument>(PeopleCollection).Find(memberFilter)
                .Project(Builders<BsonDocument>.Projection.Include(TenantIdField)).Limit(MaxProjects).ToListAsync(cancellationToken);
            var ids = memberOf.Select(d => TextOf(d, TenantIdField)).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).ToList();

            var tenants = Builders<BsonDocument>.Filter;
            var filter = tenants.Eq(IsDisabledField, false) & tenants.Or(tenants.In(TenantIdField, ids), tenants.Eq("CreatedBy", userId));
            var rows = await Root().GetCollection<BsonDocument>(TenantsCollection).Find(filter)
                .Project(Builders<BsonDocument>.Projection.Include(TenantIdField).Include(NameField).Include(EnvironmentField))
                .Limit(MaxProjects).ToListAsync(cancellationToken);
            return [.. rows
                .Select(d => new TransferProjectView(TextOf(d, TenantIdField), TextOf(d, NameField), NullIfEmpty(TextOf(d, EnvironmentField))))
                .Where(p => p.ProjectId.Length > 0)
                .DistinctBy(p => p.ProjectId, StringComparer.Ordinal)
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)];
        }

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

        private static string? NullIfEmpty(string text) => text.Length == 0 ? null : text;
    }
}
