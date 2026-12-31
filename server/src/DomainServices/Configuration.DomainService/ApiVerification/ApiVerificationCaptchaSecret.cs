using Blocks.Genesis;
using Blocks.Secrets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Configuration.DomainService.ApiVerification;

/// <summary>
/// The captcha secret for the shared check of Genesis (<see cref="IApiVerificationCaptchaSecret"/>, spec §6.7): read
/// by its ID from Blocks Secrets in the environment of the call, under a service identity of that environment. Null
/// when the secret is missing, not active or cannot be read. The value is never logged or cached.
/// </summary>
public sealed partial class ApiVerificationCaptchaSecret(IServiceScopeFactory scopeFactory, ILogger<ApiVerificationCaptchaSecret> logger)
    : IApiVerificationCaptchaSecret
{
    internal const string ServiceUserId = "blocks-os-api-verification";

    private const string DefaultOrganizationId = "default";
    private static readonly string ServiceRequestUri = new UriBuilder("internal", "api-verification") { Path = "captcha-secret" }.Uri.ToString();

    public async Task<string?> GetAsync(string secretId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(secretId))
        {
            return null;
        }

        var context = BlocksContext.GetContext();
        var tenantId = context?.TenantId;
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            // Fail closed: the environment comes from the call's context only.
            LogNoEnvironment(logger);
            return null;
        }

        var organizationId = string.IsNullOrWhiteSpace(context!.OrganizationId) ? DefaultOrganizationId : context.OrganizationId;
        try
        {
            var value = await BlocksContext.ExecuteInContext(
                ServiceContext(tenantId, organizationId),
                () => ReadAsync(secretId, cancellationToken)).ConfigureAwait(false);
            return string.IsNullOrEmpty(value) ? null : value;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Only the exception type: a secret-store message can carry the secret ID.
            LogNotRead(logger, tenantId, ex.GetType().Name);
            return null;
        }
    }

    private async Task<string?> ReadAsync(string secretId, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var secrets = scope.ServiceProvider.GetRequiredService<ISecretService>();
        var metadata = await secrets.GetAsync(secretId, cancellationToken).ConfigureAwait(false);
        if (metadata is null || !string.Equals(metadata.Status, SecretStatuses.Active, StringComparison.Ordinal))
        {
            return null;
        }

        return await secrets.GetValueAsync(secretId, cancellationToken).ConfigureAwait(false);
    }

    private static BlocksContext ServiceContext(string tenantId, string organizationId) =>
        BlocksContext.Create(
            tenantId: tenantId,
            roles: [],
            userId: ServiceUserId,
            isAuthenticated: true,
            requestUri: ServiceRequestUri,
            organizationId: organizationId,
            expireOn: DateTime.UtcNow.AddMinutes(5),
            email: string.Empty,
            permissions: [],
            userName: ServiceUserId,
            phoneNumber: string.Empty,
            displayName: ServiceUserId,
            oauthToken: string.Empty,
            originalTenantId: tenantId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "API verification captcha secret cannot be read: no environment in the context.")]
    private static partial void LogNoEnvironment(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "API verification captcha secret in environment {TenantId} cannot be read: {Failure}")]
    private static partial void LogNotRead(ILogger logger, string tenantId, string failure);
}
