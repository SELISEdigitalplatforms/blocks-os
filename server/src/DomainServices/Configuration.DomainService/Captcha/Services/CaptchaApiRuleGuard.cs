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
        /// <summary>
        /// A save of today's configuration: refused while a rule needs captcha when today's configuration was usable
        /// before, would not be usable after, and the reCAPTCHA v3 settings are not both on and usable (spec §6.5).
        /// </summary>
        Task EnsureSaveAllowedAsync(SaveCaptchaConfigRequest request, CaptchaConfigResult? existing, CancellationToken cancellationToken);

        /// <summary>A delete of today's configuration, under the same rule as a save.</summary>
        Task EnsureDeleteAllowedAsync(string id, CancellationToken cancellationToken);

        /// <summary>
        /// A change of the reCAPTCHA v3 settings: switching them off, or deleting them while they are on (or damaged),
        /// is refused while <paramref name="captchaRuleCount"/> rules need captcha and today's configuration is not
        /// usable (spec §6.5). Everything else is allowed.
        /// </summary>
        /// <param name="onBefore">The v3 settings are on or damaged now.</param>
        /// <param name="onAfter">The v3 settings are on after the change; false for a delete.</param>
        Task EnsureV3ChangeAllowedAsync(bool onBefore, bool onAfter, long captchaRuleCount, CancellationToken cancellationToken);
    }

    public sealed class CaptchaApiRuleGuard(IApiVerificationRuleStore rules, ICaptchaUsability usability) : ICaptchaApiRuleGuard
    {
        // A new record gets its ItemId from the store, so where it will sort is unknown: it is placed first, the case
        // in which an enabled but incomplete new record would be the one the shared check selects.
        private const string NewRecordId = "";

        public Task EnsureSaveAllowedAsync(SaveCaptchaConfigRequest request, CaptchaConfigResult? existing, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            var id = string.IsNullOrWhiteSpace(request.Id) ? NewRecordId : request.Id;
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

            if (await usability.IsUsableAsync(change(before), cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            // Read only now, so that a change that keeps today's configuration usable costs no more than before.
            var v3 = await usability.ReadV3Async(cancellationToken).ConfigureAwait(false);
            var v3OnAndUsable = v3.First is { IsDamaged: false, IsEnable: true }
                && await usability.IsV3UsableAsync(v3.First, cancellationToken).ConfigureAwait(false);
            if (!v3OnAndUsable)
            {
                throw new CaptchaRequiredByApiRulesException(count);
            }
        }

        public async Task EnsureV3ChangeAllowedAsync(bool onBefore, bool onAfter, long captchaRuleCount, CancellationToken cancellationToken)
        {
            if (captchaRuleCount == 0 || !onBefore || onAfter)
            {
                return;
            }

            var records = await usability.ReadRecordsAsync(cancellationToken).ConfigureAwait(false);
            if (!await usability.IsUsableAsync(records, cancellationToken).ConfigureAwait(false))
            {
                throw new CaptchaRequiredByApiRulesException(captchaRuleCount);
            }
        }
    }
}
