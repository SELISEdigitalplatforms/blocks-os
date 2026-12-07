using System.Text.RegularExpressions;

namespace Blocks.DataTransfer.Internal;

/// <summary>
/// What a credential looks like and how it is hidden (adapted from ProxySecretRedactor and ProxyTransferCodec, never
/// called). A sensitive-key match that times out fails closed: the key counts as sensitive and the value is masked.
/// </summary>
internal static partial class SecretMasking
{
    public const string Mask = "***";

    /// <summary>The legacy (v0) marker for a hidden value.</summary>
    public const string LegacyMask = "__REDACTED__";

    [GeneratedRegex(
        @"(key|token|secret|passw|pwd|signature|^sig$|auth|session|credential|cookie|bearer|jwt)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex SensitiveKeyPattern();

    public static bool IsSensitiveKey(string? key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        try
        {
            return SensitiveKeyPattern().IsMatch(key);
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    public static string? MaskValue(string? key, string? value)
    {
        if (value is null || !IsSensitiveKey(key)) return value;
        try
        {
            return SecretRefs.ContainsRef(value) ? value : Mask;
        }
        catch (RegexMatchTimeoutException)
        {
            return Mask;
        }
    }

    public static bool IsMasked(string? value) =>
        string.Equals(value, Mask, StringComparison.Ordinal) || string.Equals(value, LegacyMask, StringComparison.Ordinal);

    public static bool LooksLikeLiteralCredential(string? key, string? value)
    {
        if (string.IsNullOrEmpty(value) || IsMasked(value) || !IsSensitiveKey(key)) return false;
        try
        {
            return !SecretRefs.ContainsRef(value);
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    /// <summary>
    /// A user-info password becomes <c>***</c>; each query value under a sensitive key becomes <c>***</c> unless it is a
    /// <c>{{$VAR}}</c>. Everything else, encoding included, is kept byte for byte. A URL without a scheme has only its
    /// query masked.
    /// </summary>
    public static string MaskUrlCredentials(string? url, out bool masked)
    {
        masked = false;
        if (string.IsNullOrEmpty(url)) return string.Empty;

        var result = MaskUserInfo(url, ref masked);
        return MaskQuery(result, ref masked);
    }

    private static string MaskUserInfo(string url, ref bool masked)
    {
        var schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd <= 0 || !IsScheme(url.AsSpan(0, schemeEnd))) return url;

        var authorityStart = schemeEnd + 3;
        var authorityEnd = url.IndexOfAny(['/', '?', '#'], authorityStart);
        if (authorityEnd < 0) authorityEnd = url.Length;

        var at = url.LastIndexOf('@', authorityEnd - 1, authorityEnd - authorityStart);
        if (at < 0) return url;

        var colon = url.IndexOf(':', authorityStart, at - authorityStart);
        if (colon < 0) return url;

        var password = url[(colon + 1)..at];
        if (password.Length == 0 || password == Mask) return url;

        masked = true;
        return string.Concat(url.AsSpan(0, colon + 1), Mask, url.AsSpan(at));
    }

    private static string MaskQuery(string url, ref bool masked)
    {
        var queryStart = url.IndexOf('?', StringComparison.Ordinal);
        if (queryStart < 0) return url;

        var fragmentStart = url.IndexOf('#', queryStart);
        var query = fragmentStart < 0 ? url[(queryStart + 1)..] : url[(queryStart + 1)..fragmentStart];
        var changed = false;
        var parts = query.Split('&').Select(part =>
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0) return part;
            var value = part[(eq + 1)..];
            if (value == Mask) return part;
            var shown = MaskValue(Unescape(part[..eq]), Unescape(value));
            if (shown != Mask) return part;
            changed = true;
            return part[..(eq + 1)] + Mask;
        }).ToList();

        if (!changed) return url;

        masked = true;
        return url[..(queryStart + 1)] + string.Join('&', parts) + (fragmentStart < 0 ? string.Empty : url[fragmentStart..]);
    }

    private static string Unescape(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value.Replace('+', ' '));
        }
        catch (UriFormatException)
        {
            return value;
        }
    }

    private static bool IsScheme(ReadOnlySpan<char> scheme)
    {
        if (!char.IsAsciiLetter(scheme[0])) return false;
        foreach (var c in scheme)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '+' && c != '-' && c != '.') return false;
        }

        return true;
    }
}
