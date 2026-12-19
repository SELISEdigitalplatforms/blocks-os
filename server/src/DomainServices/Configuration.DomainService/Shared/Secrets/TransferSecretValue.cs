using Blocks.Secrets;

namespace Configuration.DomainService.Shared.Secrets;

/// <summary>
/// Reads one linked secret's value for an environment migration with "Copy secrets" on. Runs as the caller in the
/// current context (the source project), so the caller's own rights and audit apply.
/// </summary>
internal static class TransferSecretValue
{
    /// <summary>The value; null when there is no secret id or the secret is gone, archived or locked.</summary>
    public static async Task<string?> ReadAsync(ISecretService secrets, string? secretId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(secretId)) return null;
        try
        {
            return await secrets.GetValueAsync(secretId, ct).ConfigureAwait(false);
        }
        catch (SecretException ex) when (ex is SecretNotFoundException or SecretStateException)
        {
            return null;
        }
    }
}
