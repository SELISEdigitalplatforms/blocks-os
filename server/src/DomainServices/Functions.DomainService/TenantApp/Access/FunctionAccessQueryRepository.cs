using System.Text.RegularExpressions;
using Blocks.Genesis;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Access
{
    /// <summary>A role row: slug and name.</summary>
    public sealed record IamRoleRow(string Slug, string Name);

    /// <summary>A user row: id, display name and email (nothing else of the user document is read).</summary>
    public sealed record IamUserRow(string Id, string Name, string? Email);

    /// <summary>Read-only searches of the project's IAM roles and users (project database) for the "Who can call" panel.</summary>
    public interface IFunctionAccessQueryRepository
    {
        Task<bool> OrganizationExistsAsync(string tenantId, string organizationId, CancellationToken cancellationToken = default);

        /// <summary>The active roles of the organization with these slugs (at most <paramref name="limit"/>).</summary>
        Task<IReadOnlyList<IamRoleRow>> GetRolesAsync(string tenantId, string organizationId, IReadOnlyCollection<string> slugs, int limit, CancellationToken cancellationToken = default);

        /// <summary>Active roles of the organization whose name or slug contains <paramref name="search"/>, by name.</summary>
        Task<(IReadOnlyList<IamRoleRow> Items, long Total)> SearchRolesAsync(string tenantId, string organizationId, string? search, int skip, int limit, CancellationToken cancellationToken = default);

        /// <summary>Users whose direct permissions in the organization hold <paramref name="resource"/>, by name or email text.</summary>
        Task<(IReadOnlyList<IamUserRow> Items, long Total)> SearchDirectUsersAsync(string tenantId, string organizationId, string resource, string? search, int skip, int limit, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionAccessQueryRepository"/>
    public sealed class FunctionAccessQueryRepository(IDbContextProvider db) : IFunctionAccessQueryRepository
    {
        private const string Id = "_id";
        private const string Name = "Name";
        private const string Slug = "Slug";
        private const string Email = "Email";
        private const string FirstName = "FirstName";
        private const string LastName = "LastName";
        private const string UserName = "UserName";
        private const string OrganizationId = "OrganizationId";
        private const string IsArchived = "IsArchived";

        private static readonly FilterDefinitionBuilder<BsonDocument> F = Builders<BsonDocument>.Filter;

        private IMongoCollection<BsonDocument> Collection(string tenantId, string name) => db.GetCollection<BsonDocument>(tenantId, name);

        public async Task<bool> OrganizationExistsAsync(string tenantId, string organizationId, CancellationToken cancellationToken = default)
        {
            if (organizationId == FunctionAccessCatalog.DefaultOrganization) return true;
            var count = await Collection(tenantId, FunctionAccessCatalog.OrganizationsCollection)
                .CountDocumentsAsync(F.Eq(Id, organizationId), new CountOptions { Limit = 1 }, cancellationToken);
            return count > 0;
        }

        public async Task<IReadOnlyList<IamRoleRow>> GetRolesAsync(string tenantId, string organizationId, IReadOnlyCollection<string> slugs, int limit, CancellationToken cancellationToken = default)
        {
            if (slugs.Count == 0) return [];
            var docs = await Collection(tenantId, FunctionAccessCatalog.RolesCollection)
                .Find(ActiveRoles(organizationId) & F.In(Slug, slugs))
                .Project(RoleFields).Sort(Builders<BsonDocument>.Sort.Ascending(Name)).Limit(limit)
                .ToListAsync(cancellationToken);
            return [.. docs.Select(ToRole)];
        }

        public async Task<(IReadOnlyList<IamRoleRow> Items, long Total)> SearchRolesAsync(string tenantId, string organizationId, string? search, int skip, int limit, CancellationToken cancellationToken = default)
        {
            var filter = ActiveRoles(organizationId) & Contains(search, Name, Slug);
            var collection = Collection(tenantId, FunctionAccessCatalog.RolesCollection);
            var total = await collection.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
            var docs = await collection.Find(filter).Project(RoleFields)
                .Sort(Builders<BsonDocument>.Sort.Ascending(Name).Ascending(Id)).Skip(skip).Limit(limit)
                .ToListAsync(cancellationToken);
            return ([.. docs.Select(ToRole)], total);
        }

        public async Task<(IReadOnlyList<IamUserRow> Items, long Total)> SearchDirectUsersAsync(string tenantId, string organizationId, string resource, string? search, int skip, int limit, CancellationToken cancellationToken = default)
        {
            var filter = F.AnyEq($"Permissions.{organizationId}", resource) & Contains(search, FirstName, LastName, Email, UserName);
            var collection = Collection(tenantId, FunctionAccessCatalog.UsersCollection);
            var total = await collection.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
            var docs = await collection.Find(filter)
                .Project(Builders<BsonDocument>.Projection.Include(FirstName).Include(LastName).Include(Email).Include(UserName))
                .Sort(Builders<BsonDocument>.Sort.Ascending(FirstName).Ascending(Id)).Skip(skip).Limit(limit)
                .ToListAsync(cancellationToken);
            return ([.. docs.Select(ToUser)], total);
        }

        private static FilterDefinition<BsonDocument> ActiveRoles(string organizationId)
            => F.Eq(OrganizationId, organizationId) & F.Ne(IsArchived, true);

        /// <summary>Any of the fields contains the text (case-insensitive, the text matched literally); no filter for an empty text.</summary>
        private static FilterDefinition<BsonDocument> Contains(string? search, params string[] fields)
        {
            if (string.IsNullOrWhiteSpace(search)) return F.Empty;
            var pattern = new BsonRegularExpression(Regex.Escape(search.Trim()), "i");
            return F.Or(fields.Select(field => F.Regex(field, pattern)));
        }

        private static readonly ProjectionDefinition<BsonDocument> RoleFields = Builders<BsonDocument>.Projection.Include(Name).Include(Slug);

        private static IamRoleRow ToRole(BsonDocument doc)
        {
            var slug = Text(doc, Slug) ?? string.Empty;
            return new IamRoleRow(slug, Text(doc, Name) ?? slug);
        }

        private static IamUserRow ToUser(BsonDocument doc)
        {
            var name = string.Join(' ', new[] { Text(doc, FirstName), Text(doc, LastName) }.Where(n => !string.IsNullOrWhiteSpace(n)));
            var email = Text(doc, Email);
            return new IamUserRow(doc[Id].ToString() ?? string.Empty, name.Length > 0 ? name : Text(doc, UserName) ?? email ?? string.Empty, email);
        }

        private static string? Text(BsonDocument doc, string field)
            => doc.TryGetValue(field, out var value) && value.IsString ? value.AsString : null;
    }
}
