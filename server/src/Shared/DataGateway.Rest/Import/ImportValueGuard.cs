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
        if (DefaultReferenceMessage().IsMatch(message))
            return true;
        foreach (var record in records)
        {
            foreach (var value in Values(record))
            {
                if (Shows(message, value))
                    return true;
            }
        }
        return false;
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

    private static IEnumerable<string> Values(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    foreach (var value in Values(property.Value))
                        yield return value;
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    foreach (var value in Values(item))
                        yield return value;
                }
                break;
            case JsonValueKind.String:
                var text = element.GetString() ?? string.Empty;
                yield return text;
                yield return text.Trim();
                if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date))
                {
                    yield return date.ToString(CultureInfo.CurrentCulture);
                    yield return date.ToString(CultureInfo.InvariantCulture);
                    yield return date.ToUniversalTime().ToString(CultureInfo.CurrentCulture);
                    yield return date.ToUniversalTime().ToString(CultureInfo.InvariantCulture);
                }
                break;
            case JsonValueKind.Number:
                yield return element.GetRawText();
                if (element.TryGetInt64(out var whole))
                {
                    yield return whole.ToString(CultureInfo.InvariantCulture);
                    yield return whole.ToString(CultureInfo.CurrentCulture);
                }
                if (element.TryGetDouble(out var real))
                {
                    yield return real.ToString(CultureInfo.InvariantCulture);
                    yield return real.ToString(CultureInfo.CurrentCulture);
                }
                if (element.TryGetDecimal(out var exact))
                {
                    yield return exact.ToString(CultureInfo.InvariantCulture);
                    yield return exact.ToString(CultureInfo.CurrentCulture);
                }
                break;
            case JsonValueKind.True:
            case JsonValueKind.False:
                yield return element.GetRawText();
                yield return element.GetBoolean().ToString(CultureInfo.InvariantCulture);
                break;
        }
    }
}
