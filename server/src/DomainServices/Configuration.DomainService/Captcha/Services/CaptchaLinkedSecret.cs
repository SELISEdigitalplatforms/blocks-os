using Blocks.Secrets;
using Configuration.DomainService.Shared.Secrets;
using Microsoft.Extensions.Logging;

namespace Configuration.DomainService.Captcha.Services
{
    /// <summary>A new secret value applied to a configuration's linked secret.</summary>
    /// <param name="SecretId">The linked secret after the change.</param>
    /// <param name="Status">Its status after the change.</param>
    /// <param name="CreatedSecretId">Set when a new secret was created, so a failed write can retire it again.</param>
    public sealed record CaptchaSecretChange(string SecretId, string Status, string? CreatedSecretId);

    /// <summary>
    /// The steps on a captcha configuration's linked secret that today's configuration and the reCAPTCHA v3 settings
    /// share: create or rotate it when a new value is sent, retire a secret a failed write created, and the audit row.
    /// No value is ever logged or returned.
    /// </summary>
    public sealed class CaptchaLinkedSecret(ISecretService secretService, ISecretAuditService audit, ILogger logger)
    {
        /// <summary>
        /// Applies a new value. A missing or broken (archived or missing) pointer cannot be rotated, so a new secret of
        /// type <c>service</c> is created; otherwise (active, locked or unavailable) the linked secret is rotated, and a
        /// failure comes through the secret store's own exceptions. The old secret of a broken pointer is not touched.
        /// </summary>
        public async Task<CaptchaSecretChange> ApplyValueAsync(
            string? secretId, string status, string value, string secretName, string description, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(secretId) || LinkedSecretStatus.IsBroken(status))
            {
                var created = await secretService.SetAsync(new SetSecretRequest
                {
                    Name = secretName,
                    Type = SecretTypes.Service,
                    Value = value,
                    Description = description
                }, cancellationToken).ConfigureAwait(false);
                return new CaptchaSecretChange(created, LinkedSecretStatus.Active, created);
            }

            await secretService.RotateAsync(secretId, new RotateSecretRequest { Value = value }, cancellationToken).ConfigureAwait(false);
            return new CaptchaSecretChange(secretId, status, null);
        }

        /// <summary>
        /// Retires a secret this save created when the configuration could not be written, so a failed save leaves no
        /// unreferenced active secret behind. Best effort: the caller rethrows the original failure either way.
        /// </summary>
        public async Task CompensateAsync(string? createdSecretId, string configurationKind, string configurationId)
        {
            if (string.IsNullOrEmpty(createdSecretId))
            {
                return;
            }

            try
            {
                await secretService.DeleteAsync(createdSecretId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                logger.LogError(
                    exception,
                    "Captcha configuration repair failed and its new secret could not be retired. Reconcile {ConfigurationKind} configuration {ConfigurationId}.",
                    configurationKind,
                    LogSafe.Value(configurationId));
            }
        }

        /// <summary>
        /// Records a config-side audit row through the existing <c>ISecretAuditService</c>, without changing its
        /// signature: a throwaway <c>Secret</c> carrying only <paramref name="secretName"/> is passed so
        /// <c>SecretName</c> on the log reads sensibly, even though no such secret document is read or written here.
        /// </summary>
        public Task RecordAuditAsync(SecretCallerContext caller, string action, string secretName, string? secretId, CancellationToken cancellationToken) =>
            audit.RecordAsync(
                caller,
                action,
                secret: new Secret { Name = secretName },
                secretId: secretId,
                cancellationToken: cancellationToken);
    }
}
