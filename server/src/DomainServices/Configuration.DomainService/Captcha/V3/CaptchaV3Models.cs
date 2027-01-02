using Configuration.DomainService.Shared.Secrets;

namespace Configuration.DomainService.Captcha.V3;

/// <summary>Body of <c>POST /api/os/captcha-v3/save</c> (spec §6.2).</summary>
public sealed class SaveCaptchaV3ConfigRequest
{
    /// <summary>Omitted: false. The first save leaves v3 off unless this says otherwise.</summary>
    public bool IsEnable { get; set; }

    /// <summary>The site key. Omitted: empty. Stored trimmed.</summary>
    public string? CaptchaKey { get; set; }

    /// <summary>Omitted: 0.5 on the first save, otherwise the stored value.</summary>
    public double? Threshold { get; set; }

    /// <summary>The new secret value. Omitted or empty: the stored secret stays. Never returned or logged.</summary>
    public string? CaptchaSecret { get; set; }
}

/// <summary>
/// The reCAPTCHA v3 settings in an answer (spec §6.2). Never carries the secret value, nor the row's ID (the address
/// needs none). In a damaged row, <see cref="IsEnable"/> is true and fields that cannot be read are null.
/// </summary>
public sealed class CaptchaV3ConfigResult
{
    public bool IsEnable { get; set; }

    public string? CaptchaKey { get; set; }

    public double? Threshold { get; set; }

    /// <summary>ID of the linked secret, as on today's configuration.</summary>
    public string? SecretId { get; set; }

    /// <summary>One of the <see cref="LinkedSecretStatus"/> values.</summary>
    public string SecretStatus { get; set; } = LinkedSecretStatus.None;

    /// <summary>Site key, threshold and an active secret are there (spec §6.4), whether on or off.</summary>
    public bool IsUsable { get; set; }

    /// <summary>The API Verification rules of the environment that need captcha.</summary>
    public long CaptchaRuleCount { get; set; }
}

/// <summary>The refusal codes of a v3 save (spec §6.3), answered as <c>400</c>.</summary>
public static class CaptchaV3ErrorCodes
{
    public const string ThresholdInvalid = "captcha_v3_threshold_invalid";
    public const string SiteKeyRequired = "captcha_v3_site_key_required";
    public const string SecretRequired = "captcha_v3_secret_required";
}
