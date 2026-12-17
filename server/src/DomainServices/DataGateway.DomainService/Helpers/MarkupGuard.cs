using System.Collections;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp;
using AngleSharp.Html;
using AngleSharp.Html.Parser;
using Blocks.Genesis.DataAccess.Rules;
using Ganss.Xss;

namespace DataGateway.DomainService.Helpers;

/// <summary>
/// Makes record text safe to show as HTML: markup is cleaned down to safe formatting, and links that run script are
/// refused (pen-test finding #171, stored cross-site scripting).
/// <para>
/// The gateway stores what it is sent, and the apps built on it may render a field as HTML. A value such as
/// <c>&lt;script&gt;…&lt;/script&gt;</c> or <c>&lt;img src=x onerror=…&gt;</c> would then run in the browser of everyone
/// who views the record. The edge firewall inspects only the first 128 KB of a body, so the gateway cleans such values
/// itself, on every record write (insert, insertMany, update, updateMany, upsert, batch, import), before any check
/// and before anything is written.
/// </para>
/// <para>
/// Text holding nothing an HTML parser reads as a tag start (<c>&lt;</c> + letter, <c>&lt;/</c> + letter, <c>&lt;!</c>,
/// <c>&lt;?</c>) is plain text and is kept as sent: <c>a &lt; b</c>, <c>x&lt;=5</c>. Text that does hold markup is run
/// through an allowlist sanitizer (formatting, lists, tables, links, images; no script, event handlers, frames, forms,
/// SVG, comments or script links). When the sanitizer keeps everything, the value is kept byte for byte, so rich text
/// such as <c>&lt;p&gt;Test&lt;/p&gt;</c> is stored unchanged; otherwise the cleaned HTML is stored. A value that is a
/// JSON document is cleaned string by string, so it stays valid JSON.
/// </para>
/// A value starting with a <c>javascript:</c>, <c>vbscript:</c> or <c>data:text/html</c> link is refused (ignoring
/// case, leading blanks and the tabs and line breaks a browser removes from a link): it is not HTML, so there is
/// nothing to clean, and no app needs to store one.
/// </summary>
public static class MarkupGuard
{
    public const string ValidationType = "Markup";

    /// <summary>The refusal for a field, e.g. <c>Field 'Link' starts with a script link (javascript:, vbscript: or data:text/html), which is not allowed.</c></summary>
    public static string ErrorMessage(string path) =>
        $"Field '{path}' starts with a script link (javascript:, vbscript: or data:text/html), which is not allowed.";

    private static readonly string[] ScriptSchemes = ["javascript:", "vbscript:", "data:text/html"];

    // The longest scheme above; a link is read no further than this.
    private const int MaxSchemeLength = 14;

    // Pasted images: rich-text editors store them inline. SVG is left out: it can carry script.
    private static readonly string[] ImageDataPrefixes =
        ["data:image/png;", "data:image/jpeg;", "data:image/jpg;", "data:image/gif;", "data:image/webp;"];

    private static readonly HtmlSanitizer Sanitizer = CreateSanitizer();

    private static readonly JsonSerializerOptions JsonOutput = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>What <see cref="Clean"/> did: the fields whose markup was cleaned, and the fields refused.</summary>
    public sealed record Outcome(IReadOnlyList<string> CleanedPaths, IReadOnlyList<string> RefusedPaths);

    /// <summary>
    /// Cleans the markup in every string of <paramref name="input"/> in place (nested objects and lists too) and names
    /// the fields refused. Nested fields are dotted (<c>Address.Street</c>); a list's items share the list's path.
    /// </summary>
    public static Outcome Clean(IDictionary<string, object?> input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var cleaned = new List<string>();
        var refused = new List<string>();
        CleanObject(input, string.Empty, cleaned, refused);
        return new Outcome(cleaned, refused);
    }

    /// <summary>Adds one error for each refused field path.</summary>
    public static void AddErrors(Outcome outcome, DataValidationResult result)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(result);
        foreach (var path in outcome.RefusedPaths)
            result.AddError(path, ErrorMessage(path), ValidationType);
    }

    /// <summary>
    /// The safe form of one value: <paramref name="value"/> itself when it is already safe, the cleaned HTML or JSON
    /// otherwise, or <see langword="null"/> when it is refused (it starts with a script link).
    /// </summary>
    public static string? CleanText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (StartsWithScriptLink(value))
            return null;
        if (TryCleanJson(value, out var json))
            return json;
        if (!HasTagOpen(value))
            return value;

        var sanitized = Sanitizer.Sanitize(value);
        // Kept as sent only when the sanitizer kept the whole parsed tree. Its removal events are not enough: the CSS
        // parser drops what it can't read (e.g. url(javascript:…)) without raising one.
        return sanitized == Serialize(value) ? value : sanitized;
    }

    private static void CleanObject(IDictionary<string, object?> input, string parentPath, List<string> cleaned, List<string> refused)
    {
        foreach (var name in input.Keys.ToList())
        {
            var path = string.IsNullOrEmpty(parentPath) ? name : $"{parentPath}.{name}";
            var value = input[name];
            if (value is string text)
            {
                var safe = CleanText(text);
                if (safe is null)
                    AddOnce(refused, path);
                else if (!ReferenceEquals(safe, text))
                {
                    input[name] = safe;
                    AddOnce(cleaned, path);
                }
            }
            else
                CleanNested(value, path, cleaned, refused);
        }
    }

    private static void CleanNested(object? value, string path, List<string> cleaned, List<string> refused)
    {
        switch (value)
        {
            case null or string:
                return;
            case IDictionary<string, object?> nested:
                CleanObject(nested, path, cleaned, refused);
                return;
            case IReadOnlyDictionary<string, object?> readOnly:
                // Can't be written back: anything that needs cleaning is refused instead.
                foreach (var (name, item) in readOnly)
                    RefuseIfUnsafe(item, $"{path}.{name}", refused);
                return;
            case IList list when !list.IsReadOnly:
                for (var i = 0; i < list.Count; i++)
                {
                    if (list[i] is string text)
                    {
                        var safe = CleanText(text);
                        if (safe is null)
                            AddOnce(refused, path);
                        else if (!ReferenceEquals(safe, text))
                        {
                            list[i] = safe;
                            AddOnce(cleaned, path);
                        }
                    }
                    else
                        CleanNested(list[i], path, cleaned, refused);
                }
                return;
            case IEnumerable items:
                foreach (var item in items)
                    RefuseIfUnsafe(item, path, refused);
                return;
        }
    }

    private static void RefuseIfUnsafe(object? value, string path, List<string> refused)
    {
        switch (value)
        {
            case string text:
                if (!ReferenceEquals(CleanText(text), text))
                    AddOnce(refused, path);
                return;
            case IReadOnlyDictionary<string, object?> nested:
                foreach (var (name, item) in nested)
                    RefuseIfUnsafe(item, $"{path}.{name}", refused);
                return;
            case IDictionary<string, object?> nested:
                foreach (var (name, item) in nested)
                    RefuseIfUnsafe(item, $"{path}.{name}", refused);
                return;
            case IEnumerable items:
                foreach (var item in items)
                    RefuseIfUnsafe(item, path, refused);
                return;
        }
    }

    private static void AddOnce(List<string> paths, string path)
    {
        if (!paths.Contains(path))
            paths.Add(path);
    }

    /// <summary>
    /// A value that is a JSON object or array (e.g. a messages list kept as text) is cleaned string by string, so it
    /// stays valid JSON; a JSON string such as <c>"<script&gt;"</c> is read as the browser would get it, decoded.
    /// </summary>
    private static bool TryCleanJson(string value, out string? result)
    {
        result = value;
        var start = value.AsSpan().TrimStart();
        if (start.IsEmpty || (start[0] != '{' && start[0] != '['))
            return false;

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(value);
        }
        catch (JsonException)
        {
            return false;
        }

        if (root is null)
            return false;
        var outcome = CleanJsonNode(root);
        result = outcome switch
        {
            JsonOutcome.Refused => null,
            JsonOutcome.Changed => root.ToJsonString(JsonOutput),
            _ => value,
        };
        return true;
    }

    private enum JsonOutcome { Unchanged, Changed, Refused }

    private static JsonOutcome CleanJsonNode(JsonNode node)
    {
        var outcome = JsonOutcome.Unchanged;
        switch (node)
        {
            case JsonObject obj:
                foreach (var (name, child) in obj.ToList())
                {
                    if (child is JsonValue leaf && leaf.TryGetValue<string>(out var text))
                        outcome = Max(outcome, CleanJsonLeaf(text, safe => obj[name] = safe));
                    else if (child is not null)
                        outcome = Max(outcome, CleanJsonNode(child));
                }
                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    var child = array[i];
                    var index = i;
                    if (child is JsonValue leaf && leaf.TryGetValue<string>(out var text))
                        outcome = Max(outcome, CleanJsonLeaf(text, safe => array[index] = safe));
                    else if (child is not null)
                        outcome = Max(outcome, CleanJsonNode(child));
                }
                break;
        }
        return outcome;
    }

    private static JsonOutcome CleanJsonLeaf(string text, Action<string> replace)
    {
        var safe = CleanText(text);
        if (safe is null)
            return JsonOutcome.Refused;
        if (ReferenceEquals(safe, text))
            return JsonOutcome.Unchanged;
        replace(safe);
        return JsonOutcome.Changed;
    }

    private static JsonOutcome Max(JsonOutcome a, JsonOutcome b) => a > b ? a : b;

    /// <summary>The value parsed and printed as the sanitizer does, with nothing removed.</summary>
    private static string Serialize(string html)
    {
        var document = new HtmlParser().ParseDocument("<!doctype html><html><body>" + html);
        return document.Body!.ChildNodes.ToHtml(HtmlMarkupFormatter.Instance);
    }

    private static HtmlSanitizer CreateSanitizer()
    {
        var sanitizer = new HtmlSanitizer();
        // Rich text needs no forms, and their controls can post data elsewhere.
        foreach (var tag in new[] { "form", "input", "button", "select", "option", "optgroup", "textarea", "datalist", "keygen", "output", "fieldset", "legend", "menuitem" })
            sanitizer.AllowedTags.Remove(tag);
        foreach (var attribute in new[] { "action", "method", "enctype", "accept-charset", "name" })
            sanitizer.AllowedAttributes.Remove(attribute);
        // Editors mark alignment, lists and mentions with classes and data- attributes; neither can run script.
        sanitizer.AllowedAttributes.Add("class");
        sanitizer.AllowDataAttributes = true;
        sanitizer.AllowedSchemes.Add("mailto");
        sanitizer.AllowedSchemes.Add("tel");
        sanitizer.FilterUrl += (_, e) =>
        {
            if (e.Tag.NodeName == "IMG" && ImageDataPrefixes.Any(p => e.OriginalUrl.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                e.SanitizedUrl = e.OriginalUrl;
        };
        return sanitizer;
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
