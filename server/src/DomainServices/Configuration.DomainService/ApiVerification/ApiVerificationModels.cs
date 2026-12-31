namespace Configuration.DomainService.ApiVerification;

/// <summary>One API as the API Verification page shows it: its catalog entry and its rule (spec §6.4).</summary>
public sealed class ApiVerificationItem
{
    public string ApiName { get; set; } = string.Empty;

    public string Service { get; set; } = string.Empty;

    public bool SupportsCaptcha { get; set; }

    public bool SupportsMfa { get; set; }

    public bool IsPublic { get; set; }

    /// <summary>False for a rule whose API is no longer in the catalog.</summary>
    public bool InCatalog { get; set; }

    public bool RequireCaptcha { get; set; }

    public bool RequireMfa { get; set; }

    public bool AllowUserless { get; set; }

    public bool AllowBackground { get; set; }
}

/// <summary>The answer of the list API: whether each check can be switched on, and every API.</summary>
public sealed class ApiVerificationListResult
{
    public bool CaptchaAvailable { get; set; }

    public bool MfaAvailable { get; set; }

    public IReadOnlyList<ApiVerificationItem> Apis { get; set; } = [];
}

/// <summary>The whole rule of one API. Omitted booleans are false.</summary>
public sealed class SaveApiVerificationRuleRequest
{
    public string? ApiName { get; set; }

    public bool RequireCaptcha { get; set; }

    public bool RequireMfa { get; set; }

    public bool AllowUserless { get; set; }

    public bool AllowBackground { get; set; }
}

public sealed class DeleteApiVerificationRuleRequest
{
    public string? ApiName { get; set; }
}

/// <summary>The <c>errors.code</c> values of the rule APIs (spec §6.4).</summary>
public static class ApiVerificationErrorCodes
{
    public const string ApiNameRequired = "api_name_required";
    public const string CheckRequired = "check_required";
    public const string ApiNotFound = "api_not_found";
    public const string CheckNotSupported = "check_not_supported";
    public const string OptionNotSupported = "option_not_supported";
    public const string CaptchaNotConfigured = "captcha_not_configured";
    public const string MfaNotEnabled = "mfa_not_enabled";
}
