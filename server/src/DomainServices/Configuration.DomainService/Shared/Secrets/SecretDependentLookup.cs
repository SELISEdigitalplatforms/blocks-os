using Blocks.Genesis;
using Configuration.DomainService.Captcha.ResponseModel;
using Configuration.DomainService.Captcha.Services;
using Configuration.DomainService.Captcha.V3;
using Configuration.DomainService.Shared.Services;

namespace Configuration.DomainService.Shared.Secrets
{
    /// <inheritdoc />
    /// <remarks>
    /// Three reads, all against the caller's own tenant database: every CAPTCHA record under the
    /// shared store key, every reCAPTCHA v3 row (key <c>captcha-v3</c>, read raw so a damaged row
    /// is seen too), and the mail configurations whose client secret or password reference
    /// equals the id. No secret is
    /// read, so the answer is the same whether the secret is active, archived or already purged —
    /// which is what lets the Purge dialog still name the configurations it is about to break.
    /// </remarks>
    public sealed class SecretDependentLookup : ISecretDependentLookup
    {
        private readonly IKeyValueStore _store;
        private readonly IConfigurationRepository _configurationRepository;
        private readonly ICaptchaV3Store _v3Store;

        public SecretDependentLookup(IKeyValueStore store, IConfigurationRepository configurationRepository, ICaptchaV3Store v3Store)
        {
            _store = store;
            _configurationRepository = configurationRepository;
            _v3Store = v3Store;
        }

        public async Task<SecretDependentsResult> FindAsync(string secretId, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(secretId);

            var captchas = await _store
                .GetAllAsync<CaptchaConfigResult>(CaptchaConfigService.StoreKey, tags: null, impersonated: true, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            var v3 = await _v3Store.ReadAsync(cancellationToken).ConfigureAwait(false);

            var mails = await _configurationRepository
                .GetMailConfigurationsBySecretReferenceAsync(secretId)
                .ConfigureAwait(false);

            var dependents = captchas
                .Where(item => string.Equals(item.Value.SecretId, secretId, StringComparison.Ordinal))
                .Select(item => new SecretDependent
                {
                    Kind = SecretDependent.CaptchaKind,
                    Id = item.ItemId,
                    Name = item.Value.Provider
                })
                .Concat(v3.All
                    .Where(row => string.Equals(row.SecretId, secretId, StringComparison.Ordinal))
                    .Take(1)
                    .Select(_ => new SecretDependent
                    {
                        Kind = SecretDependent.CaptchaKind,
                        Id = CaptchaV3Store.StoreKey,
                        Name = CaptchaV3ConfigService.ProviderName
                    }))
                .Concat(mails.Select(mail => new SecretDependent
                {
                    Kind = SecretDependent.MailKind,
                    Id = mail.ItemId,
                    Name = mail.Name
                }))
                .ToList();

            return new SecretDependentsResult { SecretId = secretId, Dependents = dependents };
        }
    }
}
