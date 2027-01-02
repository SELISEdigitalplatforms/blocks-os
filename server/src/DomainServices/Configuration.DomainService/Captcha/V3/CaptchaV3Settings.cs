using MongoDB.Bson;

namespace Configuration.DomainService.Captcha.V3;

/// <summary>
/// The stored reCAPTCHA v3 settings (spec §6.1): the <c>Value</c> of a <c>KeyValueStores</c> row under the key
/// <c>captcha-v3</c>. Genesis reads these four fields for its v3 check; <see cref="Threshold"/> is stored as a double.
/// Never carries a secret value, only the ID of the linked secret.
/// </summary>
public sealed class CaptchaV3Record
{
    public bool IsEnable { get; set; }

    /// <summary>The site key, stored trimmed.</summary>
    public string CaptchaKey { get; set; } = string.Empty;

    public string? SecretId { get; set; }

    /// <summary>0.0 to 1.0, both included.</summary>
    public double Threshold { get; set; }
}

/// <summary>
/// One <c>captcha-v3</c> row as read raw. A damaged row (spec §6.1: the value is missing, null or not a document, or
/// one of the four fields has the wrong type) counts as switched on and not usable; its readable fields are kept.
/// </summary>
public sealed record CaptchaV3Settings(string ItemId, bool IsDamaged, bool IsEnable, string? CaptchaKey, string? SecretId, double? Threshold)
{
    /// <summary>On, or damaged: the settings Genesis would check (spec §6.4).</summary>
    public bool CountsAsOn => IsDamaged || IsEnable;

    /// <summary>Not damaged, with a site key, a linked secret ID and a threshold from 0.0 to 1.0. The secret's status is checked separately.</summary>
    public bool IsComplete =>
        !IsDamaged
        && !string.IsNullOrWhiteSpace(CaptchaKey)
        && !string.IsNullOrWhiteSpace(SecretId)
        && CaptchaV3Threshold.IsValid(Threshold);

    /// <summary>Reads one raw <c>KeyValueStores</c> document, the same way Genesis does (S1, §6.1).</summary>
    public static CaptchaV3Settings Of(BsonDocument row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var id = row.GetValue("_id", BsonNull.Value);
        var itemId = id.IsString ? id.AsString : id.ToString() ?? string.Empty;
        if (!row.TryGetValue("Value", out var raw) || raw is not BsonDocument value)
        {
            return new CaptchaV3Settings(itemId, true, true, null, null, null);
        }

        var readable = TryBool(value, nameof(CaptchaV3Record.IsEnable), out var isEnable);
        readable &= TryString(value, nameof(CaptchaV3Record.CaptchaKey), out var captchaKey);
        readable &= TryString(value, nameof(CaptchaV3Record.SecretId), out var secretId);
        readable &= TryNumber(value, nameof(CaptchaV3Record.Threshold), out var threshold);
        return readable
            ? new CaptchaV3Settings(itemId, false, isEnable, captchaKey, secretId, threshold)
            : new CaptchaV3Settings(itemId, true, true, captchaKey, secretId, threshold);
    }

    // Missing or null: false. Another type than a boolean: damaged.
    private static bool TryBool(BsonDocument row, string name, out bool value)
    {
        value = false;
        if (!row.TryGetValue(name, out var raw) || raw.IsBsonNull)
        {
            return true;
        }

        if (!raw.IsBoolean)
        {
            return false;
        }

        value = raw.AsBoolean;
        return true;
    }

    // Missing or null: null. Another type than a string: damaged.
    private static bool TryString(BsonDocument row, string name, out string? value)
    {
        value = null;
        if (!row.TryGetValue(name, out var raw) || raw.IsBsonNull)
        {
            return true;
        }

        if (!raw.IsString)
        {
            return false;
        }

        value = raw.AsString;
        return true;
    }

    // Missing or null: null. Any BSON number: its value. Another type: damaged.
    private static bool TryNumber(BsonDocument row, string name, out double? value)
    {
        value = null;
        if (!row.TryGetValue(name, out var raw) || raw.IsBsonNull)
        {
            return true;
        }

        switch (raw.BsonType)
        {
            case BsonType.Int32:
                value = raw.AsInt32;
                return true;
            case BsonType.Int64:
                value = raw.AsInt64;
                return true;
            case BsonType.Double:
                value = raw.AsDouble;
                return true;
            case BsonType.Decimal128:
                value = ToDouble(raw.AsDecimal128);
                return true;
            default:
                return false;
        }
    }

    private static double ToDouble(Decimal128 number)
    {
        if (Decimal128.IsNaN(number) || Decimal128.IsInfinity(number))
        {
            return double.NaN;
        }

        try
        {
            return Decimal128.ToDouble(number);
        }
        catch (OverflowException)
        {
            return double.NaN;
        }
    }
}

/// <summary>The threshold rule of spec §6.3: a finite number from 0.0 to 1.0, both included.</summary>
public static class CaptchaV3Threshold
{
    public const double Default = 0.5;

    public static bool IsValid(double? threshold) =>
        threshold is { } value && double.IsFinite(value) && value >= 0.0 && value <= 1.0;
}

/// <summary>Every <c>captcha-v3</c> row of the environment, ordered by <c>ItemId</c> (ordinal).</summary>
public sealed record CaptchaV3Rows(IReadOnlyList<CaptchaV3Settings> All)
{
    public static CaptchaV3Rows None { get; } = new([]);

    /// <summary>The row that counts for reading, saving and checking (spec §6.1), or null when none is saved.</summary>
    public CaptchaV3Settings? First => All.Count == 0 ? null : All[0];

    /// <summary>On or damaged: the v3 settings are the version that would be checked (spec §6.4).</summary>
    public bool CountsAsOn => First?.CountsAsOn == true;
}
