using System.Collections;
using Blocks.Genesis.DataAccess.Rules;

namespace DataGateway.DomainService.Helpers;

/// <summary>
/// Refuses record text a browser could run as script: HTML markup, and links that run script.
/// <para>
/// The gateway stores what it is sent, and the apps built on it may render a field as HTML. A value such as
/// <c>&lt;script&gt;…&lt;/script&gt;</c> or <c>&lt;img src=x onerror=…&gt;</c> would then run in the browser of everyone
/// who views the record (stored cross-site scripting, pen-test finding #171). The edge firewall was the only control
/// and it inspects only the first 128 KB of a body, so the gateway refuses such values itself, on every record write
/// (insert, insertMany, update, updateMany, upsert, batch, import), before anything is written.
/// </para>
/// <para>
/// A value is refused when it holds anything an HTML parser reads as the start of a tag: <c>&lt;</c> followed by an
/// ASCII letter, <c>&lt;/</c> followed by a letter, <c>&lt;!</c> or <c>&lt;?</c>. This is the parser's own "tag open"
/// rule, so it is not a list of known-bad tags that a new tag or attribute could slip past. Text such as
/// <c>a &lt; b</c>, <c>&lt;3</c> or <c>x&lt;=5</c> is not markup and is kept. A value is also refused when it starts
/// with a <c>javascript:</c>, <c>vbscript:</c> or <c>data:text/html</c> link, ignoring case, leading blanks and the tabs
/// and line breaks a browser removes from a link.
/// </para>
/// Every string is checked, also inside nested objects and lists. Text that is only escaped (<c>&amp;lt;b&amp;gt;</c>) is
/// not markup: an HTML page shows it as text.
/// </summary>
public static class MarkupGuard
{
    public const string ValidationType = "Markup";

    /// <summary>The refusal for a field, e.g. <c>Field 'Description' contains HTML markup or a script link, which is not allowed.</c></summary>
    public static string ErrorMessage(string path) =>
        $"Field '{path}' contains HTML markup or a script link, which is not allowed.";

    private static readonly string[] ScriptSchemes = ["javascript:", "vbscript:", "data:text/html"];

    // The longest scheme above; a link is read no further than this.
    private const int MaxSchemeLength = 14;

    /// <summary>Adds one error for each field path holding a refused value (once per path, also for a list).</summary>
    public static void AddErrors(IReadOnlyDictionary<string, object?> input, DataValidationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        foreach (var path in FindPaths(input))
            result.AddError(path, ErrorMessage(path), ValidationType);
    }

    /// <summary>The field paths holding a refused value, in input order, each once. Nested fields are dotted (<c>Address.Street</c>).</summary>
    public static IReadOnlyList<string> FindPaths(IReadOnlyDictionary<string, object?> input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var paths = new List<string>();
        Collect(input, string.Empty, paths);
        return paths;
    }

    /// <summary>True when a browser could run <paramref name="value"/> as script, if a page shows it as HTML or uses it as a link.</summary>
    public static bool IsRefused(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return HasTagOpen(value) || StartsWithScriptLink(value);
    }

    private static void Collect(IReadOnlyDictionary<string, object?> input, string parentPath, List<string> paths)
    {
        foreach (var (name, value) in input)
            CollectValue(value, string.IsNullOrEmpty(parentPath) ? name : $"{parentPath}.{name}", paths);
    }

    private static void CollectValue(object? value, string path, List<string> paths)
    {
        switch (value)
        {
            case null:
                return;
            case string text:
                if (IsRefused(text) && !paths.Contains(path))
                    paths.Add(path);
                return;
            case IReadOnlyDictionary<string, object?> nested:
                Collect(nested, path, paths);
                return;
            case IDictionary<string, object?> nested:
                Collect(new Dictionary<string, object?>(nested), path, paths);
                return;
            case IEnumerable items:
                // A list's items share the list field's path, as the required-field errors name them.
                foreach (var item in items)
                    CollectValue(item, path, paths);
                return;
        }
    }

    private static bool HasTagOpen(string value)
    {
        for (var i = value.IndexOf('<', StringComparison.Ordinal); i >= 0 && i < value.Length - 1; i = value.IndexOf('<', i + 1))
        {
            var next = value[i + 1];
            if (char.IsAsciiLetter(next) || next is '!' or '?')
                return true;
            if (next == '/' && i + 2 < value.Length && char.IsAsciiLetter(value[i + 2]))
                return true;
        }
        return false;
    }

    private static bool StartsWithScriptLink(string value)
    {
        // As a browser reads a link: leading blanks and control characters are dropped, and tabs and line breaks
        // are removed anywhere (so "java\tscript:" is "javascript:").
        Span<char> scheme = stackalloc char[MaxSchemeLength];
        var length = 0;
        var started = false;
        foreach (var c in value)
        {
            if (!started && c <= ' ')
                continue;
            started = true;
            if (c is '\t' or '\n' or '\r')
                continue;
            scheme[length++] = char.ToLowerInvariant(c);
            if (length == MaxSchemeLength)
                break;
        }

        var read = scheme[..length];
        foreach (var candidate in ScriptSchemes)
        {
            if (read.StartsWith(candidate, StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}
