using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Blocks.DataTransfer.Internal;

/// <summary>
/// The <c>{{$VAR.name}}</c> references in text and JSON (grammar of ProxyVarRef: a name in <c>[A-Za-z0-9._:-]</c>).
/// Names are distinct (ordinal) in first-seen order. Nothing is masked here, so a match timeout is an ordinary
/// exception.
/// </summary>
internal static partial class SecretRefs
{
    [GeneratedRegex(@"\{\{\$VAR\.([A-Za-z0-9._:-]+)\}\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Pattern();

    public static bool ContainsRef(string? value) => !string.IsNullOrEmpty(value) && Pattern().IsMatch(value);

    public static IReadOnlyList<string> Names(string? text)
    {
        var names = new List<string>();
        Collect(text, names, new HashSet<string>(StringComparer.Ordinal));
        return names;
    }

    /// <summary>Only string values are scanned, never property names, depth-first in document order.</summary>
    public static IReadOnlyList<string> Names(JsonNode? node)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<JsonNode?>();
        stack.Push(node);
        while (stack.Count > 0)
        {
            switch (stack.Pop())
            {
                case JsonObject obj:
                    foreach (var child in obj.Select(p => p.Value).Reverse()) stack.Push(child);
                    break;
                case JsonArray array:
                    for (var i = array.Count - 1; i >= 0; i--) stack.Push(array[i]);
                    break;
                case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                    Collect(value.GetValue<string>(), names, seen);
                    break;
            }
        }

        return names;
    }

    private static void Collect(string? text, List<string> names, HashSet<string> seen)
    {
        if (string.IsNullOrEmpty(text)) return;
        foreach (Match match in Pattern().Matches(text))
        {
            var name = match.Groups[1].Value;
            if (seen.Add(name)) names.Add(name);
        }
    }
}
