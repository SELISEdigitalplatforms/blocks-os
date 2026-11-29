namespace Proxy.DomainService.Repositories
{
    /// <summary>Reads the per-tenant <c>Permissions</c> collection (permission grants to roles).</summary>
    public interface IPermissionRepository
    {
        /// <summary>
        /// Which of <paramref name="permissions"/> are granted to one of <paramref name="roles"/> in the caller's
        /// organization (not archived), each once.
        /// </summary>
        Task<IReadOnlyList<string>> GetRolePermissionsAsync(
            string tenantId,
            IReadOnlyCollection<string> roles,
            string? organizationId,
            IReadOnlyCollection<string> permissions,
            CancellationToken cancellationToken = default);
    }
}
