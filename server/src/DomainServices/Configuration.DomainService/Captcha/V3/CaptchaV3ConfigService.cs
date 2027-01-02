using Blocks.Secrets;
using Configuration.DomainService.ApiVerification;
using Configuration.DomainService.Captcha.Services;
using Configuration.DomainService.Shared.Secrets;
using Configuration.DomainService.Shared.Services;
using Microsoft.Extensions.Logging;

namespace Configuration.DomainService.Captcha.V3;

/// <summary>
/// The reCAPTCHA v3 settings of the environment of the signed-in context (blocks-os#653, spec §6.1 to §6.5): one set
/// per environment under the key <c>captcha-v3</c>, with its own linked secret (type <c>service</c>, name
/// <c>captcha-v3</c>). The secret value is never returned, logged or audited.
/// </summary>
public interface ICaptchaV3ConfigService
{
    /// <summary>The settings, or null when none are saved. A failed read throws.</summary>
    Task<CaptchaV3ConfigResult?> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the settings after the checks of spec §6.3, in that order: threshold, site key and active secret when on,
    /// then the API Verification rules (<see cref="CaptchaRequiredByApiRulesException"/>). Nothing is written, the
    /// secret included, before all have passed.
    /// </summary>
    Task<ServiceOutcome<CaptchaV3ConfigResult>> SaveAsync(SaveCaptchaV3ConfigRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Archives every linked secret, then removes all rows under the key. Deleting settings that are on is refused
    /// while rules need captcha and today's configuration is not usable. Nothing saved: no change.
    /// </summary>
    Task DeleteAsync(CancellationToken cancellationToken = default);
}

public sealed class CaptchaV3ConfigService : ICaptchaV3ConfigService
{
    /// <summary>Name of the linked secret, and of the audit rows.</summary>
    public const string SecretName = "captcha-v3";

    /// <summary>The provider name of the v3 settings in the Archive and Purge warning and the environment copy.</summary>
    public const string ProviderName = "recaptcha-v3";

    private readonly ICaptchaV3Store _store;
    private readonly ISecretService _secretService;
    private readonly ISecretAuthorizationService _authorization;
    private readonly IApiVerificationRuleStore _rules;
    private readonly ICaptchaApiRuleGuard _guard;
    private readonly ILogger<CaptchaV3ConfigService> _logger;
    private readonly CaptchaLinkedSecret _linkedSecret;

    public CaptchaV3ConfigService(
        ICaptchaV3Store store,
        ISecretService secretService,
        ISecretAuditService audit,
        ISecretAuthorizationService authorization,
        IApiVerificationRuleStore rules,
        ICaptchaApiRuleGuard guard,
        ILogger<CaptchaV3ConfigService> logger)
    {
        _store = store;
        _secretService = secretService;
        _authorization = authorization;
        _rules = rules;
        _guard = guard;
        _logger = logger;
        _linkedSecret = new CaptchaLinkedSecret(secretService, audit, logger);
    }

    public async Task<CaptchaV3ConfigResult?> GetAsync(CancellationToken cancellationToken = default)
    {
        var first = (await _store.ReadAsync(cancellationToken).ConfigureAwait(false)).First;
        if (first is null)
        {
            return null;
        }

        var count = await _rules.CountCaptchaRulesAsync(cancellationToken).ConfigureAwait(false);
        var status = await ResolveStatusAsync(first.SecretId, cancellationToken).ConfigureAwait(false);
        return ResultOf(first.IsDamaged || first.IsEnable, first.CaptchaKey, first.Threshold, first.SecretId, status, first.IsComplete, count);
    }

    public async Task<ServiceOutcome<CaptchaV3ConfigResult>> SaveAsync(SaveCaptchaV3ConfigRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var caller = _authorization.ResolveContext();
        var first = (await _store.ReadAsync(cancellationToken).ConfigureAwait(false)).First;

        // 1. The threshold, also when v3 is off. Omitted: the stored value, or 0.5 when there is none to keep.
        var threshold = request.Threshold ?? (CaptchaV3Threshold.IsValid(first?.Threshold) ? first!.Threshold!.Value : CaptchaV3Threshold.Default);
        if (!CaptchaV3Threshold.IsValid(threshold))
        {
            return Refused(CaptchaV3ErrorCodes.ThresholdInvalid);
        }

        // 2. A site key when on.
        var siteKey = request.CaptchaKey?.Trim() ?? string.Empty;
        if (request.IsEnable && siteKey.Length == 0)
        {
            return Refused(CaptchaV3ErrorCodes.SiteKeyRequired);
        }

        // 3. An active secret after the save when on: a new value replaces a missing or dead secret or rotates an
        // active one; a locked or unreadable secret cannot be made active by this save.
        var secretId = first?.SecretId;
        var status = await ResolveStatusAsync(secretId, cancellationToken).ConfigureAwait(false);
        var newValue = string.IsNullOrEmpty(request.CaptchaSecret) ? null : request.CaptchaSecret;
        var activeAfter = newValue is null
            ? status == LinkedSecretStatus.Active
            : status is LinkedSecretStatus.None or LinkedSecretStatus.Active || LinkedSecretStatus.IsBroken(status);
        if (request.IsEnable && !activeAfter)
        {
            return Refused(CaptchaV3ErrorCodes.SecretRequired);
        }

        // 4. The API Verification rules (409 through the existing filter).
        var count = await _rules.CountCaptchaRulesAsync(cancellationToken).ConfigureAwait(false);
        await _guard.EnsureV3ChangeAllowedAsync(first?.CountsAsOn == true, request.IsEnable, count, cancellationToken).ConfigureAwait(false);

        string? createdSecretId = null;
        if (newValue is not null)
        {
            var change = await _linkedSecret.ApplyValueAsync(
                secretId, status, newValue, SecretName, $"{ProviderName} configuration", cancellationToken).ConfigureAwait(false);
            secretId = change.SecretId;
            status = change.Status;
            createdSecretId = change.CreatedSecretId;
        }

        var record = new CaptchaV3Record { IsEnable = request.IsEnable, CaptchaKey = siteKey, SecretId = secretId, Threshold = threshold };
        await WriteAsync(first, record, createdSecretId, cancellationToken).ConfigureAwait(false);

        var action = first is null ? SecretAuditActions.ConfigSet : SecretAuditActions.ConfigUpdate;
        await _linkedSecret.RecordAuditAsync(caller, action, SecretName, secretId, cancellationToken).ConfigureAwait(false);

        var complete = new CaptchaV3Settings(string.Empty, false, record.IsEnable, record.CaptchaKey, record.SecretId, record.Threshold).IsComplete;
        return ServiceOutcome<CaptchaV3ConfigResult>.Ok(ResultOf(record.IsEnable, record.CaptchaKey, record.Threshold, secretId, status, complete, count));
    }

    public async Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        var caller = _authorization.ResolveContext();
        var rows = await _store.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (rows.First is null)
        {
            return;
        }

        if (rows.CountsAsOn)
        {
            var count = await _rules.CountCaptchaRulesAsync(cancellationToken).ConfigureAwait(false);
            await _guard.EnsureV3ChangeAllowedAsync(true, false, count, cancellationToken).ConfigureAwait(false);
        }

        // The linked secrets are retired first: if that fails, the settings stay in place, still pointing at them. A
        // secret that is already archived or purged counts as retired.
        foreach (var secretId in rows.All.Select(r => r.SecretId).Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal))
        {
            await LinkedSecretRetirement.RetireAsync(_secretService, secretId!, cancellationToken).ConfigureAwait(false);
        }

        await _store.DeleteAllAsync(cancellationToken).ConfigureAwait(false);
        await _linkedSecret.RecordAuditAsync(caller, SecretAuditActions.ConfigDelete, SecretName, rows.First.SecretId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the first row (the one that counts), or adds it when none exists or it was removed in the meantime. A
    /// secret this save created is archived again when the write fails.
    /// </summary>
    private async Task WriteAsync(CaptchaV3Settings? first, CaptchaV3Record record, string? createdSecretId, CancellationToken cancellationToken)
    {
        try
        {
            if (first is null || !await _store.UpdateAsync(first.ItemId, record, cancellationToken).ConfigureAwait(false))
            {
                await _store.AddAsync(record, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            await _linkedSecret.CompensateAsync(createdSecretId, SecretName, CaptchaV3Store.StoreKey).ConfigureAwait(false);
            throw;
        }
    }

    private Task<string> ResolveStatusAsync(string? secretId, CancellationToken cancellationToken) =>
        LinkedSecretStatus.ResolveAsync(_secretService, secretId, _logger, SecretName, CaptchaV3Store.StoreKey, cancellationToken);

    private static CaptchaV3ConfigResult ResultOf(
        bool isEnable, string? captchaKey, double? threshold, string? secretId, string status, bool complete, long count) => new()
    {
        IsEnable = isEnable,
        CaptchaKey = captchaKey,
        Threshold = threshold,
        SecretId = secretId,
        SecretStatus = status,
        IsUsable = complete && status == LinkedSecretStatus.Active,
        CaptchaRuleCount = count,
    };

    private static ServiceOutcome<CaptchaV3ConfigResult> Refused(string code) => ServiceOutcome<CaptchaV3ConfigResult>.BadRequest(code);
}
