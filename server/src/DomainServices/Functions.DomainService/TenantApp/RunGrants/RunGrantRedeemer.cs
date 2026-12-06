using Blocks.Genesis;
using Microsoft.Extensions.Logging;

namespace Functions.DomainService.TenantApp.RunGrants
{
    /// <summary>Trades a Genesis delegation grant for a fresh access token of its user (IAM token exchange).</summary>
    public interface IRunGrantRedeemer
    {
        /// <summary>The token, or null when IAM refused (user inactive, version or stamp changed, session ended) or could not be reached.</summary>
        Task<string?> RedeemAsync(string tenantId, string grantId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IRunGrantRedeemer"/>
    /// <remarks>
    /// The old runner's <c>DelegatedRunAccessTokenResolver</c>: Genesis' <see cref="IDelegatedTokenProvider"/> signs
    /// the exchange with the tenant's salt (so the grant id alone is useless) and IAM re-reads the user each time, then
    /// mints the token with the user's current roles. The provider reads the grant and the tenant from ambient context;
    /// both are set inside an async method, so they never leak back to the request. Every call redeems afresh: the
    /// provider's per-grant cache is dropped afterwards, so a later attempt is re-checked by IAM.
    /// </remarks>
    public sealed class GenesisRunGrantRedeemer(IDelegatedTokenProvider provider, ITenants tenants, ILogger<GenesisRunGrantRedeemer> logger) : IRunGrantRedeemer
    {
        /// <summary>A slow IAM must not hold the service's door request (its answer wait is 15 s).</summary>
        internal TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);

        public async Task<string?> RedeemAsync(string tenantId, string grantId, CancellationToken cancellationToken = default)
        {
            if (!DelegationGrantStore.IsWellFormed(grantId)) return null;
            Tenant? tenant;
            try
            {
                tenant = tenants.GetTenantByID(tenantId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Could not look up tenant {TenantId} to redeem a run grant ({ExceptionType})", tenantId, ex.GetType().Name); // NOSONAR S6667 — type only: the message may hold request data
                return null;
            }

            if (tenant is null) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            try
            {
                return await RedeemInContextAsync(tenant, grantId, timeout.Token);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "IAM did not redeem a run grant of tenant {TenantId} within {Seconds}s", tenantId, Timeout.TotalSeconds);
                return null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("A run grant of tenant {TenantId} could not be redeemed ({ExceptionType})", tenantId, ex.GetType().Name); // NOSONAR S6667 — type only: the message may hold request data
                return null;
            }
            finally
            {
                provider.Invalidate(grantId);
            }
        }

        private async Task<string?> RedeemInContextAsync(Tenant tenant, string grantId, CancellationToken cancellationToken)
        {
            // Tenant only: the identity of the token comes from the grant record in IAM, never from here.
            BlocksContext.SetContext(BlocksContext.Create(
                tenantId: tenant.TenantId,
                roles: [],
                userId: string.Empty,
                isAuthenticated: false,
                requestUri: string.Empty,
                organizationId: string.Empty,
                expireOn: DateTime.UtcNow.AddMinutes(5),
                email: string.Empty,
                permissions: [],
                userName: string.Empty,
                phoneNumber: string.Empty,
                displayName: string.Empty,
                oauthToken: string.Empty,
                originalTenantId: tenant.TenantId,
                applicationDomain: tenant.Applications?.FirstOrDefault()?.Domain ?? string.Empty,
                impersonated: false,
                impersonationSessionId: string.Empty), changeContext: true);
            DelegatedTokenContext.Set(grantId);
            try
            {
                var token = await provider.GetTokenAsync(cancellationToken);
                return string.IsNullOrWhiteSpace(token) ? null : token;
            }
            finally
            {
                DelegatedTokenContext.Clear();
            }
        }
    }
}
