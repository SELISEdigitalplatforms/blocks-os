namespace Blocks.Secrets;

/// <summary>
/// Value reads for the HTTP API (<c>/secrets/value</c>, <c>/secrets/values</c>). Same as
/// <see cref="ISecretService.GetValueAsync"/> / <see cref="ISecretService.GetValuesAsync"/>, except that a
/// <see cref="SecretTypes.Service"/> secret is never returned.
/// </summary>
/// <remarks>
/// A <see cref="SecretTypes.Service"/> secret is a platform credential that only the application reads, in process,
/// through <see cref="ISecretService"/>. That path cannot tell an application read from a user's: the application
/// reads these secrets inside user requests (sending mail, an upload, a sign-in), under the user's context. So the
/// rule lives here, on the API path only, and binds root callers too. A refused read answers like an unknown id
/// (<see cref="SecretNotFoundException"/>, 404) and is audited as <see cref="SecretAuditActions.AccessDenied"/> with
/// <see cref="SecretAuditReasons.ServiceSecretApiRead"/>. <see cref="SecretTypes.Api"/> and
/// <see cref="SecretTypes.Both"/> secrets are read exactly as before.
/// </remarks>
public interface ISecretApiValueReader
{
    Task<string> GetValueAsync(string secretId, CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, string>> GetValuesAsync(
        IReadOnlyCollection<string> secretIds,
        CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ISecretApiValueReader"/>
public sealed class SecretApiValueReader : ISecretApiValueReader
{
    private readonly ISecretService _secrets;
    private readonly ISecretRepository _repository;
    private readonly ISecretAuthorizationService _authorization;
    private readonly ISecretAuditService _audit;

    public SecretApiValueReader(
        ISecretService secrets,
        ISecretRepository repository,
        ISecretAuthorizationService authorization,
        ISecretAuditService audit)
    {
        _secrets = secrets;
        _repository = repository;
        _authorization = authorization;
        _audit = audit;
    }

    public async Task<string> GetValueAsync(string secretId, CancellationToken cancellationToken = default)
    {
        await RefuseServiceSecretsAsync([secretId], cancellationToken).ConfigureAwait(false);
        return await _secrets.GetValueAsync(secretId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<string, string>> GetValuesAsync(
        IReadOnlyCollection<string> secretIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(secretIds);

        // The batch size and every other rule are ISecretService's; only within its limit is each id looked at here.
        if (secretIds.Count > 0 && secretIds.Count <= SecretDefaults.MaxBatchSize)
            await RefuseServiceSecretsAsync(secretIds, cancellationToken).ConfigureAwait(false);

        return await _secrets.GetValuesAsync(secretIds, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Strict, like the batch read: one service secret refuses the whole request, so a caller never gets a partial
    /// set that looks complete. Unknown ids are left to <see cref="ISecretService"/>, which answers them the same way.
    /// </summary>
    private async Task RefuseServiceSecretsAsync(IEnumerable<string> secretIds, CancellationToken cancellationToken)
    {
        var caller = _authorization.ResolveContext();
        foreach (var secretId in secretIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal))
        {
            var secret = await _repository.GetAsync(caller.TenantId, secretId, cancellationToken).ConfigureAwait(false);
            if (secret is null || !string.Equals(secret.Type, SecretTypes.Service, StringComparison.Ordinal))
                continue;

            await _audit.RecordAsync(
                caller,
                SecretAuditActions.AccessDenied,
                secret,
                SecretAuditOutcomes.Denied,
                SecretAuditReasons.ServiceSecretApiRead,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            throw new SecretNotFoundException(secretId);
        }
    }
}
