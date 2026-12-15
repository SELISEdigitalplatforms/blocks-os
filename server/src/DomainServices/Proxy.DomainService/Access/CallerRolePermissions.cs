using Blocks.Genesis;
using Proxy.DomainService.Repositories;

namespace Proxy.DomainService.Access
{
    /// <summary>The permissions asked about that the caller's roles grant (sorted, each once).</summary>
    public sealed record CallerRolePermissionsView(IReadOnlyList<string> Granted);

    /// <summary>
    /// Which of the asked permissions the signed-in caller's roles grant in its organization (the tenant's
    /// <c>Permissions</c> collection) — the same grants <c>[ProtectedEndPoint]</c> and the proxy gateway count. Old
    /// functions' permission rules counted them too; migrated functions ask here with the caller's own token. Only the
    /// caller's own roles are read, so it learns nothing about other users.
    /// </summary>
    public interface ICallerRolePermissions
    {
        Task<CallerRolePermissionsView> GrantedAsync(BlocksContext? caller, IReadOnlyList<string>? permissions, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="ICallerRolePermissions"/>
    public sealed class CallerRolePermissions(IPermissionRepository repository) : ICallerRolePermissions
    {
        /// <summary>The access rule limits of a function (blocks-functions contracts ACCESS_LIMITS).</summary>
        public const int MaxPermissions = 50;
        public const int MaxPermissionChars = 128;

        public async Task<CallerRolePermissionsView> GrantedAsync(BlocksContext? caller, IReadOnlyList<string>? permissions, CancellationToken cancellationToken = default)
        {
            var asked = Asked(permissions);
            var roles = (caller?.Roles ?? []).Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.Ordinal).ToArray();
            if (caller is null || string.IsNullOrEmpty(caller.TenantId) || asked.Length == 0 || roles.Length == 0)
                return new CallerRolePermissionsView([]);
            var granted = await repository.GetRolePermissionsAsync(caller.TenantId, roles, caller.OrganizationId, asked, cancellationToken);
            return new CallerRolePermissionsView([.. granted.Where(asked.Contains).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
        }

        /// <summary>
        /// The asked names within the access rule limits, each once: blank and over-long names are dropped and only the
        /// first <see cref="MaxPermissions"/> count, so the answer never covers more than a function rule can ask.
        /// </summary>
        private static string[] Asked(IReadOnlyList<string>? names)
            => [.. (names ?? []).Where(n => !string.IsNullOrWhiteSpace(n) && n.Length <= MaxPermissionChars).Distinct(StringComparer.Ordinal).Take(MaxPermissions)];
    }
}
