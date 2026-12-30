using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using MongoDB.Driver;

namespace Functions.DomainService.TenantApp.Access
{
    /// <summary>
    /// Reads the project's IAM <c>Permissions</c> (project database) for the permission of a function. Read only: the OS
    /// console creates the permission through IAM's own API (<c>permissions/create</c>).
    /// </summary>
    public interface IFunctionPermissionRepository
    {
        /// <summary>Every organization's copy of <paramref name="resource"/>, archived ones too.</summary>
        Task<IReadOnlyList<Permission>> GetByResourceAsync(string tenantId, string resource, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionPermissionRepository"/>
    public sealed class FunctionPermissionRepository(IDbContextProvider db) : IFunctionPermissionRepository
    {
        public async Task<IReadOnlyList<Permission>> GetByResourceAsync(string tenantId, string resource, CancellationToken cancellationToken = default)
            => await db.GetCollection<Permission>(tenantId, FunctionAccessCatalog.PermissionsCollection)
                .Find(p => p.Resource == resource)
                .ToListAsync(cancellationToken);
    }
}
