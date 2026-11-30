using Blocks.Genesis;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Proxy.DomainService.Repositories
{
    /// <summary>
    /// MongoDB-backed <see cref="IPermissionRepository"/>: the same grants the Data gateway counts for its
    /// callers (<c>DataGatewayTokenAuthenticator</c>) and <c>[ProtectedEndPoint]</c> checks. One <c>distinct</c>
    /// query over the permissions asked about, so the database returns each granted one once.
    /// </summary>
    public sealed class PermissionRepository : IPermissionRepository
    {
        private const string CollectionName = "Permissions";

        /// <summary>The organization a blank <c>org_id</c> claim stands for, as everywhere else in Blocks.</summary>
        internal const string DefaultOrganizationId = "default";

        private readonly IDbContextProvider _dbContextProvider;

        public PermissionRepository(IDbContextProvider dbContextProvider)
        {
            _dbContextProvider = dbContextProvider;
        }

        public async Task<IReadOnlyList<string>> GetRolePermissionsAsync(
            string tenantId,
            IReadOnlyCollection<string> roles,
            string? organizationId,
            IReadOnlyCollection<string> permissions,
            CancellationToken cancellationToken = default)
        {
            var collection = _dbContextProvider.GetCollection<BsonDocument>(tenantId, CollectionName);
            var filter = Filter(roles, organizationId, permissions);

            using var cursor = await collection.DistinctAsync<string>("Resource", filter, cancellationToken: cancellationToken);
            return await cursor.ToListAsync(cancellationToken);
        }

        /// <summary>
        /// One of <paramref name="permissions"/>, granted to one of <paramref name="roles"/>, in the caller's
        /// organization, not archived. A blank organization is the default one, which also owns grants written before
        /// <c>OrganizationId</c> existed (no value).
        /// </summary>
        internal static FilterDefinition<BsonDocument> Filter(
            IReadOnlyCollection<string> roles, string? organizationId, IReadOnlyCollection<string> permissions)
        {
            var filter = Builders<BsonDocument>.Filter;
            var organization = string.IsNullOrWhiteSpace(organizationId) ? DefaultOrganizationId : organizationId;
            var sameOrganization = organization == DefaultOrganizationId
                ? filter.Eq("OrganizationId", organization) | filter.Eq("OrganizationId", BsonNull.Value)
                : filter.Eq("OrganizationId", organization);

            return filter.In("Roles", roles)
                & sameOrganization
                & filter.Ne("IsArchived", true)
                & filter.In("Resource", permissions);
        }
    }
}
