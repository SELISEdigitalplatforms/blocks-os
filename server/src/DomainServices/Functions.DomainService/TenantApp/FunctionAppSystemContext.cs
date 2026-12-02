using Blocks.Genesis;

namespace Functions.DomainService.TenantApp
{
    /// <summary>
    /// Runs a block of code as the platform inside one tenant (no user): the way the secret resolver reaches a
    /// tenant's secret store from a background call. Dispose puts the caller's context back.
    /// </summary>
    public sealed class FunctionAppSystemContext : IDisposable
    {
        private readonly BlocksContext? _previous;

        private FunctionAppSystemContext(BlocksContext? previous)
        {
            _previous = previous;
        }

        public static FunctionAppSystemContext Enter(ITenants tenants, string tenantId)
        {
            ArgumentNullException.ThrowIfNull(tenants);
            var tenant = tenants.GetTenantByID(tenantId)
                ?? throw FunctionAppException.NotFound("Unknown project.");
            var previous = BlocksContext.GetContext();
            var context = BlocksContext.Create(
                tenantId: tenant.TenantId,
                roles: [],
                userId: string.Empty,
                isAuthenticated: false,
                requestUri: string.Empty,
                organizationId: string.Empty,
                expireOn: DateTime.MinValue,
                email: string.Empty,
                permissions: [],
                userName: string.Empty,
                phoneNumber: string.Empty,
                displayName: string.Empty,
                oauthToken: string.Empty,
                originalTenantId: tenant.TenantId,
                applicationDomain: tenant.Applications?.FirstOrDefault()?.Domain ?? string.Empty,
                impersonated: false,
                impersonationSessionId: string.Empty);
            BlocksContext.SetContext(context, changeContext: false);
            return new FunctionAppSystemContext(previous);
        }

        public void Dispose() => BlocksContext.SetContext(_previous, _previous is not null);
    }
}
