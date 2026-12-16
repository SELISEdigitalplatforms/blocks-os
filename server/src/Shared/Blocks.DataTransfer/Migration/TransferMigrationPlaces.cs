using Blocks.Genesis;
using Microsoft.Extensions.DependencyInjection;

namespace Blocks.DataTransfer.Migration;

/// <summary>Runs work in one environment of a migration, as the user who started it.</summary>
public interface ITransferMigrationPlaces
{
    /// <summary>
    /// Runs <paramref name="work"/> with the current user's context moved to <paramref name="tenantId"/>, in a new scope so
    /// every service reads and writes that environment. The caller's context is unchanged afterwards.
    /// </summary>
    Task<T> InAsync<T>(string tenantId, Func<IServiceProvider, Task<T>> work);
}

public sealed class TransferMigrationPlaces(IServiceScopeFactory scopes) : ITransferMigrationPlaces
{
    public async Task<T> InAsync<T>(string tenantId, Func<IServiceProvider, Task<T>> work)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentNullException.ThrowIfNull(work);
        var user = BlocksContext.GetContext() ?? throw new InvalidOperationException("A migration step needs a signed-in user.");

        // Values set here stay in this async call: the caller's context and grant come back when it returns.
        BlocksContext.SetContext(For(user, tenantId));
        using var scope = scopes.CreateScope();
        if (scope.ServiceProvider.GetService<IDelegationGrantFactory>() is { } grants
            && await grants.CreateForSendAsync().ConfigureAwait(false) is { Length: > 0 } grant)
        {
            // Calls to other Blocks services (IAM) then carry the user's token for this environment.
            DelegatedTokenContext.Set(grant);
        }

        return await work(scope.ServiceProvider).ConfigureAwait(false);
    }

    internal static BlocksContext For(BlocksContext user, string tenantId) => BlocksContext.Create(
        tenantId: tenantId,
        roles: user.Roles,
        userId: user.UserId,
        isAuthenticated: user.IsAuthenticated,
        requestUri: user.RequestUri,
        organizationId: user.OrganizationId,
        expireOn: user.ExpireOn,
        email: user.Email,
        permissions: user.Permissions,
        userName: user.UserName,
        phoneNumber: user.PhoneNumber,
        displayName: user.DisplayName,
        oauthToken: user.OAuthToken,
        originalTenantId: string.IsNullOrEmpty(user.OriginalTenantId) ? user.TenantId : user.OriginalTenantId,
        applicationDomain: user.ApplicationDomain,
        impersonated: user.Impersonated,
        impersonationSessionId: user.ImpersonationSessionId,
        clientId: user.ClientId,
        sessionId: user.SessionId);
}
