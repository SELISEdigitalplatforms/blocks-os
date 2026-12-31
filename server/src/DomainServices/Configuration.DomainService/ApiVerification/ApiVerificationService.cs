using System.Text.Json;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.Captcha.Services;
using Configuration.DomainService.Shared.Services;
using DataGateway.DomainService.Helpers;

namespace Configuration.DomainService.ApiVerification;

/// <summary>The rules of API Verification: list, get, save and delete with validation and a change record (spec §6.4).</summary>
public interface IApiVerificationService
{
    Task<ApiVerificationListResult> ListAsync(CancellationToken cancellationToken);

    Task<ServiceOutcome<ApiVerificationItem>> GetAsync(string? apiName, CancellationToken cancellationToken);

    Task<ServiceOutcome<ApiVerificationItem>> SaveAsync(SaveApiVerificationRuleRequest request, CancellationToken cancellationToken);

    Task<ServiceOutcome<bool>> DeleteAsync(DeleteApiVerificationRuleRequest request, CancellationToken cancellationToken);
}

public sealed class ApiVerificationService(
    IApiVerificationCatalog catalog,
    IApiVerificationRuleStore rules,
    ICaptchaUsability captcha,
    IMfaAvailability mfa,
    TimeProvider timeProvider) : IApiVerificationService
{
    public const string ActionSave = AuditLogDocument.ActionApiVerificationRuleSave;
    public const string ActionDelete = AuditLogDocument.ActionApiVerificationRuleDelete;
    public const string ResourceIdPrefix = "api-verification-rule:";

    private static readonly JsonSerializerOptions _detailJson = new(JsonSerializerDefaults.Web);

    public async Task<ApiVerificationListResult> ListAsync(CancellationToken cancellationToken)
    {
        var entries = await catalog.GetAsync(cancellationToken).ConfigureAwait(false);
        var saved = await rules.ListAsync(cancellationToken).ConfigureAwait(false);
        var records = await captcha.ReadRecordsAsync(cancellationToken).ConfigureAwait(false);
        var captchaAvailable = await captcha.IsUsableAsync(records, cancellationToken).ConfigureAwait(false);
        var mfaAvailable = await mfa.IsEnabledAsync(cancellationToken).ConfigureAwait(false);

        var byKey = new Dictionary<string, ApiVerificationRule>(StringComparer.Ordinal);
        foreach (var rule in saved)
        {
            byKey.TryAdd(KeyOf(rule), rule);
        }

        var apis = new List<ApiVerificationItem>(entries.Count + byKey.Count);
        foreach (var entry in entries)
        {
            apis.Add(ItemOf(entry, byKey.GetValueOrDefault(entry.Key)));
            byKey.Remove(entry.Key);
        }

        // Rules whose API left the catalog: still applied by the shared check, so still shown and switchable off.
        apis.AddRange(byKey.Values.Select(rule => ItemOf(null, rule)));
        return new ApiVerificationListResult { CaptchaAvailable = captchaAvailable, MfaAvailable = mfaAvailable, Apis = apis };
    }

    public async Task<ServiceOutcome<ApiVerificationItem>> GetAsync(string? apiName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(apiName))
        {
            return ServiceOutcome<ApiVerificationItem>.BadRequest(ApiVerificationErrorCodes.ApiNameRequired);
        }

        var key = ApiVerificationRule.KeyOf(apiName);
        var entry = await FindEntryAsync(key, cancellationToken).ConfigureAwait(false);
        var rule = await rules.FindAsync(key, cancellationToken).ConfigureAwait(false);
        return entry is null && rule is null
            ? ServiceOutcome<ApiVerificationItem>.NotFound(ApiVerificationErrorCodes.ApiNotFound)
            : ServiceOutcome<ApiVerificationItem>.Ok(ItemOf(entry, rule));
    }

    public async Task<ServiceOutcome<ApiVerificationItem>> SaveAsync(SaveApiVerificationRuleRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ApiName))
        {
            return Refused(OutcomeStatus.BadRequest, ApiVerificationErrorCodes.ApiNameRequired);
        }

        if (!request.RequireCaptcha && !request.RequireMfa)
        {
            return Refused(OutcomeStatus.BadRequest, ApiVerificationErrorCodes.CheckRequired);
        }

        var key = ApiVerificationRule.KeyOf(request.ApiName);
        var entry = await FindEntryAsync(key, cancellationToken).ConfigureAwait(false);
        var existing = await rules.FindAsync(key, cancellationToken).ConfigureAwait(false);
        if (entry is null && existing is null)
        {
            return Refused(OutcomeStatus.NotFound, ApiVerificationErrorCodes.ApiNotFound);
        }

        var old = Choice.Of(existing);
        var wanted = new Choice(request.RequireCaptcha, request.RequireMfa, request.AllowUserless, request.AllowBackground);

        // Only what this save switches on is tested, so a check that is already on never blocks switching the other off.
        var captchaOn = wanted.Captcha && !old.Captcha;
        var mfaOn = wanted.Mfa && !old.Mfa;
        if ((captchaOn && entry?.SupportsCaptcha != true) || (mfaOn && entry?.SupportsMfa != true))
        {
            return Refused(OutcomeStatus.BadRequest, ApiVerificationErrorCodes.CheckNotSupported);
        }

        var optionOn = (wanted.Userless && !old.Userless) || (wanted.Background && !old.Background);
        var publicOption = entry?.IsPublic == true && (wanted.Userless || wanted.Background);
        if (publicOption || (entry is null && optionOn))
        {
            return Refused(OutcomeStatus.BadRequest, ApiVerificationErrorCodes.OptionNotSupported);
        }

        if (captchaOn)
        {
            var records = await captcha.ReadRecordsAsync(cancellationToken).ConfigureAwait(false);
            if (!await captcha.IsUsableAsync(records, cancellationToken).ConfigureAwait(false))
            {
                return Refused(OutcomeStatus.Conflict, ApiVerificationErrorCodes.CaptchaNotConfigured);
            }
        }

        if (mfaOn && !await mfa.IsEnabledAsync(cancellationToken).ConfigureAwait(false))
        {
            return Refused(OutcomeStatus.Conflict, ApiVerificationErrorCodes.MfaNotEnabled);
        }

        var context = BlocksContext.GetContext();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var rule = new ApiVerificationRule
        {
            ApiName = entry?.Name ?? existing!.ApiName,
            ApiNameKey = key,
            Service = entry?.Service ?? existing!.Service,
            RequireCaptcha = wanted.Captcha,
            RequireMfa = wanted.Mfa,
            AllowUserless = wanted.Userless,
            AllowBackground = wanted.Background,
            LastUpdatedDate = now,
            LastUpdatedBy = context?.UserId ?? string.Empty,
        };

        await WithChangeRecordAsync(ActionSave, rule.ApiName, rule.Service, key, old, wanted, now, context,
            () => rules.SaveAsync(rule, cancellationToken), cancellationToken).ConfigureAwait(false);
        return ServiceOutcome<ApiVerificationItem>.Ok(ItemOf(entry, rule));
    }

    public async Task<ServiceOutcome<bool>> DeleteAsync(DeleteApiVerificationRuleRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ApiName))
        {
            return ServiceOutcome<bool>.BadRequest(ApiVerificationErrorCodes.ApiNameRequired);
        }

        // No catalog read: a rule can always be switched off, also when the catalog cannot be read.
        var key = ApiVerificationRule.KeyOf(request.ApiName);
        var existing = await rules.FindAsync(key, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return ServiceOutcome<bool>.Ok(true);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await WithChangeRecordAsync(ActionDelete, existing.ApiName, existing.Service, key, Choice.Of(existing), Choice.Off, now,
            BlocksContext.GetContext(), () => rules.DeleteAsync(key, cancellationToken), cancellationToken).ConfigureAwait(false);
        return ServiceOutcome<bool>.Ok(true);
    }

    /// <summary>
    /// Writes the change record, then the rule. Without the record the rule is not changed; when the rule write fails,
    /// the record is removed as far as possible and the failure is passed on.
    /// </summary>
    private async Task WithChangeRecordAsync(
        string action, string apiName, string service, string key, Choice old, Choice wanted, DateTime now, BlocksContext? context,
        Func<Task> write, CancellationToken cancellationToken)
    {
        var detail = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["apiName"] = apiName,
            ["service"] = service,
            ["old"] = JsonSerializer.Serialize(old.ToDetail(), _detailJson),
            ["new"] = JsonSerializer.Serialize(wanted.ToDetail(), _detailJson),
        };
        var record = AuditLogDocument.Build(
            action,
            AuditLogDocument.ResourceTypeDataRecord,
            ResourceIdPrefix + key,
            context?.UserId ?? string.Empty,
            context?.TenantId ?? string.Empty,
            detail,
            organizationId: context?.OrganizationId,
            nowUtc: now);
        var recordId = await rules.AddChangeRecordAsync(record, cancellationToken).ConfigureAwait(false);
        try
        {
            await write().ConfigureAwait(false);
        }
        catch
        {
            try
            {
                await rules.RemoveChangeRecordAsync(recordId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Best effort: the rule write's own failure is what the caller must see.
            }

            throw;
        }
    }

    private async Task<ApiVerificationCatalogEntry?> FindEntryAsync(string key, CancellationToken cancellationToken) =>
        (await catalog.GetAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(e => e.Key == key);

    private static ServiceOutcome<ApiVerificationItem> Refused(OutcomeStatus status, string code) => new(status, null, code);

    private static string KeyOf(ApiVerificationRule rule) =>
        string.IsNullOrEmpty(rule.ApiNameKey) ? ApiVerificationRule.KeyOf(rule.ApiName ?? string.Empty) : rule.ApiNameKey;

    private static ApiVerificationItem ItemOf(ApiVerificationCatalogEntry? entry, ApiVerificationRule? rule) => new()
    {
        ApiName = entry?.Name ?? rule?.ApiName ?? string.Empty,
        Service = entry?.Service ?? rule?.Service ?? string.Empty,
        SupportsCaptcha = entry?.SupportsCaptcha == true,
        SupportsMfa = entry?.SupportsMfa == true,
        IsPublic = entry?.IsPublic == true,
        InCatalog = entry is not null,
        RequireCaptcha = rule?.RequireCaptcha == true,
        RequireMfa = rule?.RequireMfa == true,
        AllowUserless = rule?.AllowUserless == true,
        AllowBackground = rule?.AllowBackground == true,
    };

    /// <summary>The four choices of one API; no rule is all false.</summary>
    private readonly record struct Choice(bool Captcha, bool Mfa, bool Userless, bool Background)
    {
        public static Choice Off => default;

        public static Choice Of(ApiVerificationRule? rule) =>
            rule is null ? Off : new(rule.RequireCaptcha, rule.RequireMfa, rule.AllowUserless, rule.AllowBackground);

        public Dictionary<string, bool> ToDetail() => new(StringComparer.Ordinal)
        {
            ["requireCaptcha"] = Captcha,
            ["requireMfa"] = Mfa,
            ["allowUserless"] = Userless,
            ["allowBackground"] = Background,
        };
    }
}
