namespace Proxy.DomainService.Repositories
{
    /// <summary>Reads the per-tenant <c>Permissions</c> collection (permission grants to roles).</summary>
    public interface IPermissionRepository
    {
        /// <summary>
        /// The unique permissions granted to one of <paramref name="roles"/> in the caller's organization
        /// (not archived), leaving out <paramref name="exceptPermissions"/>, which the caller already holds.
        /// </summary>
        Task<IReadOnlyList<string>> GetRolePermissionsAsync(
            string tenantId,
            IReadOnlyCollection<string> roles,
            string? organizationId,
            IReadOnlyCollection<string> exceptPermissions,
            CancellationToken cancellationToken = default);
    }
}
