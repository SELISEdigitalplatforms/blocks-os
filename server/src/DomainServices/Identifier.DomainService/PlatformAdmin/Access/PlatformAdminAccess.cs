using Blocks.Genesis;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Identifier.DomainService.PlatformAdmin.Access
{
    /// <summary>Why a caller is or is not a platform admin. Only <see cref="Allowed"/> lets a request through.</summary>
    public enum PlatformAdminAccessOutcome
    {
        Allowed,
        NotAuthenticated,
        NotImpersonated,
        NoTenant,
        TenantNotRoot,
        SigningTenantNotRoot,
        TenantLookupFailed,
    }

    /// <summary>
    /// Decides whether the current caller may use the platform admin endpoints. The rule, from the database only (no
    /// tenant id, user id or role name in code):
    /// <list type="number">
    ///   <item>the token is an impersonation token (<c>impersonated</c> claim), so the caller entered the root project
    ///   through IAM, which only allows members of that project (<c>ProjectPeoples</c>);</item>
    ///   <item>the token's tenant (<c>tenant_id</c> claim) is flagged <c>IsRootTenant</c>; a customer impersonating into
    ///   their own project fails here even if they gave themselves a role or permission of the same name there;</item>
    ///   <item>the tenant that signed the token (<see cref="BlocksContext.OriginalTenantId"/>: the request's tenant, which
    ///   Genesis validated the token signature against) is flagged <c>IsRootTenant</c> too, so Genesis's own permission
    ///   check reads the root tenant's <c>Permissions</c>.</item>
    /// </list>
    /// The per-endpoint permission (<see cref="PlatformAdminPermissions"/>) is checked on top of this by
    /// <c>[ProtectedEndPoint]</c>; <see cref="HasPermissionAsync"/> repeats that check for the console's menu.
    /// Anything missing, and any lookup error, denies.
    /// </summary>
    public interface IPlatformAdminAccess
    {
        PlatformAdminAccessOutcome Evaluate();

        /// <summary>
        /// Whether the request acts on the root tenant's own data: the token's tenant (<c>tenant_id</c>, the tenant a
        /// request reads and writes) is flagged <c>IsRootTenant</c>. A user impersonated into their own project, or a
        /// project's own token, is on that project's tenant and answers false. False with no context or no tenant
        /// (the endpoint's authentication refuses that caller); true when the lookup fails, so a guard of root data
        /// fails closed.
        /// </summary>
        bool TargetsRootTenant();

        /// <summary>
        /// The same match Genesis's <c>ProtectedEndpointAccessHandler</c> makes, for a resource the caller is not calling
        /// right now: a <c>Permissions</c> row of the signing tenant with that <c>Resource</c> in the caller's
        /// organization whose <c>Roles</c> hold one of the token's roles, or the resource among the token's direct
        /// permissions. False unless <see cref="Evaluate"/> allows the caller.
        /// </summary>
        Task<bool> HasPermissionAsync(string resource, CancellationToken cancellationToken = default);
    }

    public sealed partial class PlatformAdminAccess : IPlatformAdminAccess
    {
        internal const string PermissionsCollectionName = "Permissions";
        internal const string DefaultOrganizationId = "default";

        private readonly ITenants _tenants;
        private readonly IDbContextProvider _dbContextProvider;
        private readonly ILogger<PlatformAdminAccess> _logger;

        public PlatformAdminAccess(ITenants tenants, IDbContextProvider dbContextProvider, ILogger<PlatformAdminAccess> logger)
        {
            _tenants = tenants;
            _dbContextProvider = dbContextProvider;
            _logger = logger;
        }

        public PlatformAdminAccessOutcome Evaluate()
        {
            var context = BlocksContext.GetContext();
            if (context is null || !context.IsAuthenticated)
            {
                return PlatformAdminAccessOutcome.NotAuthenticated;
            }

            if (!context.Impersonated)
            {
                return PlatformAdminAccessOutcome.NotImpersonated;
            }

            if (string.IsNullOrWhiteSpace(context.TenantId) || string.IsNullOrWhiteSpace(context.OriginalTenantId))
            {
                return PlatformAdminAccessOutcome.NoTenant;
            }

            try
            {
                if (_tenants.GetTenantByID(context.TenantId)?.IsRootTenant != true)
                {
                    return PlatformAdminAccessOutcome.TenantNotRoot;
                }

                if (_tenants.GetTenantByID(context.OriginalTenantId)?.IsRootTenant != true)
                {
                    return PlatformAdminAccessOutcome.SigningTenantNotRoot;
                }
            }
#pragma warning disable CA1031 // Fail closed: whatever the lookup throws, the caller is not treated as root.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                // The exception type only: its message could name a host.
                LogTenantLookupFailed(_logger, ex.GetType().Name);
                return PlatformAdminAccessOutcome.TenantLookupFailed;
            }

            return PlatformAdminAccessOutcome.Allowed;
        }

        public bool TargetsRootTenant()
        {
            var context = BlocksContext.GetContext();
            if (context is null || string.IsNullOrWhiteSpace(context.TenantId))
            {
                return false;
            }

            try
            {
                return _tenants.GetTenantByID(context.TenantId)?.IsRootTenant == true;
            }
#pragma warning disable CA1031 // Fail closed: whatever the lookup throws, the request is treated as one on the root tenant.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogTenantLookupFailed(_logger, ex.GetType().Name);
                return true;
            }
        }

        public async Task<bool> HasPermissionAsync(string resource, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource) || Evaluate() != PlatformAdminAccessOutcome.Allowed)
            {
                return false;
            }

            var context = BlocksContext.GetContext()!;
            var organizationId = string.IsNullOrWhiteSpace(context.OrganizationId) ? DefaultOrganizationId : context.OrganizationId;
            var roles = context.Roles?.ToArray() ?? [];
            var directPermissions = context.Permissions?.ToArray() ?? [];

            var builder = Builders<BsonDocument>.Filter;
            var filter = builder.And(
                builder.Eq("OrganizationId", organizationId),
                builder.Eq("Resource", resource));

            // A direct grant (the resource among the token's own permissions) needs only the row; otherwise one of the
            // token's roles must be on it.
            if (!directPermissions.Contains(resource, StringComparer.Ordinal))
            {
                if (roles.Length == 0)
                {
                    return false;
                }

                filter = builder.And(filter, builder.In("Roles", roles));
            }

            try
            {
                var permissions = _dbContextProvider.GetCollection<BsonDocument>(context.OriginalTenantId, PermissionsCollectionName);
                return await permissions.Find(filter).Limit(1).AnyAsync(cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Fail closed: a lookup that fails is the same answer as no permission.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogPermissionLookupFailed(_logger, resource, ex.GetType().Name);
                return false;
            }
        }

        [LoggerMessage(Level = LogLevel.Warning, Message = "Platform admin access denied: tenant lookup failed. ErrorType={ErrorType}")]
        private static partial void LogTenantLookupFailed(ILogger logger, string errorType);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Platform admin permission lookup failed. Resource={Resource} ErrorType={ErrorType}")]
        private static partial void LogPermissionLookupFailed(ILogger logger, string resource, string errorType);
    }
}
