using System.Globalization;
using System.Text.Json;

namespace DataGateway.Rest.Import;

/// <summary>
/// T5: whether a message shows a value of the file. A value counts when it appears in the message as a whole token
/// (not inside a longer word or number); a one-character value only when quoted, so a message is not hidden just
/// because a record holds a single letter. Strings, numbers and booleans at any depth are values; field names are not.
/// A value is also looked for as the gateway may print it after reading it (a number or date written again, a trimmed
/// string), and the gateway's default reference messages (<c>Value '…' of …</c>), which always quote the submitted
/// value, are always hidden.
/// </summary>
internal static partial class ImportValueGuard
{
    [System.Text.RegularExpressions.GeneratedRegex(@"^Value '.*' of \S+ (was not found|already exists) in ", System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant, 1000)]
    private static partial System.Text.RegularExpressions.Regex DefaultReferenceMessage();

    public static bool ShowsAnyValue(string message, IEnumerable<JsonElement> records)
    {
        return DefaultReferenceMessage().IsMatch(message) || records.SelectMany(Values).Any(value => Shows(message, value));
    }

    internal static bool Shows(string message, string value)
    {
        if (value.Length == 0)
            return false;
        if (value.Length == 1)
            return message.Contains($"'{value}'", StringComparison.Ordinal) || message.Contains($"\"{value}\"", StringComparison.Ordinal);

        for (var at = message.IndexOf(value, StringComparison.Ordinal); at >= 0; at = message.IndexOf(value, at + 1, StringComparison.Ordinal))
        {
            var end = at + value.Length;
            var startsToken = at == 0 || !char.IsLetterOrDigit(message[at - 1]) || !char.IsLetterOrDigit(value[0]);
            var endsToken = end == message.Length || !char.IsLetterOrDigit(message[end]) || !char.IsLetterOrDigit(value[^1]);
            if (startsToken && endsToken)
                return true;
        }
        return false;
    }

    private static IEnumerable<string> Values(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(property => Values(property.Value)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Values),
        JsonValueKind.String => TextForms(element.GetString() ?? string.Empty),
        JsonValueKind.Number => NumberForms(element),
        JsonValueKind.True or JsonValueKind.False => [element.GetRawText(), element.GetBoolean().ToString(CultureInfo.InvariantCulture)],
        _ => [],
    };

    /// <summary>A string as written, trimmed, and (when it is a date) as the gateway may print the date again.</summary>
    private static IEnumerable<string> TextForms(string text)
    {
        yield return text;
        yield return text.Trim();
        if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date))
            yield break;
        foreach (var form in new[] { date, date.ToUniversalTime() })
        {
            yield return form.ToString(CultureInfo.CurrentCulture);
            yield return form.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>A number as written and as a whole, floating or decimal number written again.</summary>
    private static IEnumerable<string> NumberForms(JsonElement element)
    {
        var forms = new List<string> { element.GetRawText() };
        if (element.TryGetInt64(out var whole))
            forms.AddRange([whole.ToString(CultureInfo.InvariantCulture), whole.ToString(CultureInfo.CurrentCulture)]);
        if (element.TryGetDouble(out var real))
            forms.AddRange([real.ToString(CultureInfo.InvariantCulture), real.ToString(CultureInfo.CurrentCulture)]);
        if (element.TryGetDecimal(out var exact))
            forms.AddRange([exact.ToString(CultureInfo.InvariantCulture), exact.ToString(CultureInfo.CurrentCulture)]);
        return forms;
    }
}
