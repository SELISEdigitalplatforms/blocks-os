using Configuration.DomainService.ApiVerification;
using Configuration.DomainService.Captcha.RequestModel;
using Configuration.DomainService.Captcha.ResponseModel;
using Configuration.DomainService.Shared.Secrets;

namespace Configuration.DomainService.Captcha.Services
{
    /// <summary>
    /// A captcha change refused because API Verification rules need captcha and it would remove the last usable
    /// configuration (spec §6.5). <see cref="Count"/> is the number of rules with <c>RequireCaptcha</c>.
    /// </summary>
    public sealed class CaptchaRequiredByApiRulesException : Exception
    {
        public const string Code = "captcha_required_by_api_rules";

        public CaptchaRequiredByApiRulesException(long count)
            : base(Code)
        {
            Count = count;
        }

        public CaptchaRequiredByApiRulesException()
            : base(Code)
        {
        }

        public CaptchaRequiredByApiRulesException(string message)
            : base(message)
        {
        }

        public CaptchaRequiredByApiRulesException(string message, Exception innerException)
            : base(message, innerException)
        {
        }

        public long Count { get; }
    }

    /// <summary>
    /// Refuses a captcha save or delete that would leave no usable configuration while a rule requires captcha.
    /// Runs before anything is written; with no such rule it costs one count read.
    /// </summary>
    public interface ICaptchaApiRuleGuard
    {
        Task EnsureSaveAllowedAsync(SaveCaptchaConfigRequest request, CaptchaConfigResult? existing, CancellationToken cancellationToken);

        Task EnsureDeleteAllowedAsync(string id, CancellationToken cancellationToken);
    }

    public sealed class CaptchaApiRuleGuard(IApiVerificationRuleStore rules, ICaptchaUsability usability) : ICaptchaApiRuleGuard
    {
        // A new record gets its ItemId from the store, so where it will sort is unknown: it is placed first, the case
        // in which an enabled but incomplete new record would be the one the shared check selects.
        private const string NewRecordId = "";

        public Task EnsureSaveAllowedAsync(SaveCaptchaConfigRequest request, CaptchaConfigResult? existing, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            var id = string.IsNullOrWhiteSpace(request.Id) ? NewRecordId : request.Id!;
            // A sent value becomes the active secret (rotated in, or a new one); otherwise the linked secret stays.
            var sendsSecret = !string.IsNullOrEmpty(request.CaptchaSecret);
            var changed = new CaptchaCandidate(
                id,
                request.IsEnable,
                request.Provider,
                request.CaptchaKey,
                sendsSecret ? "sent" : existing?.SecretId,
                sendsSecret ? LinkedSecretStatus.Active : null);
            return EnsureAllowedAsync(records => [.. records.Where(r => r.ItemId != id), changed], cancellationToken);
        }

        public Task EnsureDeleteAllowedAsync(string id, CancellationToken cancellationToken) =>
            EnsureAllowedAsync(records => [.. records.Where(r => r.ItemId != id)], cancellationToken);

        private async Task EnsureAllowedAsync(
            Func<IReadOnlyList<CaptchaCandidate>, IReadOnlyList<CaptchaCandidate>> change, CancellationToken cancellationToken)
        {
            var count = await rules.CountCaptchaRulesAsync(cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                return;
            }

            var before = await usability.ReadRecordsAsync(cancellationToken).ConfigureAwait(false);
            if (!await usability.IsUsableAsync(before, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            if (!await usability.IsUsableAsync(change(before), cancellationToken).ConfigureAwait(false))
            {
                throw new CaptchaRequiredByApiRulesException(count);
            }
        }
    }
}
