using System.Text.Json;

namespace DataGateway.Rest.Import;

/// <summary>
/// T5: whether a message shows a value of the file. A value counts when it appears in the message as a whole token
/// (not inside a longer word or number); a one-character value only when quoted, so a message is not hidden just
/// because a record holds a single letter. Strings, numbers and booleans at any depth are values; field names are not.
/// </summary>
internal static class ImportValueGuard
{
    public static bool ShowsAnyValue(string message, IEnumerable<JsonElement> records)
    {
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
                yield return element.GetString() ?? string.Empty;
                break;
            case JsonValueKind.Number:
            case JsonValueKind.True:
            case JsonValueKind.False:
                yield return element.GetRawText();
                break;
        }
    }
}
