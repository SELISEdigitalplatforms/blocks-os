using System.Text;
using System.Text.RegularExpressions;
using CompatReplay;

namespace CompatReplay.Tests;

/// <summary>One GET snapshot endpoint and the write-like calls found behind it.</summary>
internal sealed record ScanResult(SnapshotEntry Entry, bool Resolved, IReadOnlyList<string> Methods, IReadOnlyList<string> Evidence);

/// <summary>
/// Looks for GET actions that write. For every GET entry of the snapshot it finds the controller action in
/// <c>import/&lt;repo&gt;</c> (areas not folded yet) or <c>server/src</c>, then follows the calls it makes into service and
/// repository methods of the same code base, two levels deep, and records every call whose PascalCase name holds a
/// write word (Claim, Insert, Update, Upsert, Delete, Remove, Save, Write, Create, Set, Publish, Send, Enqueue, Store,
/// Exchange and a few more). It is a text scan, so names that collide produce false positives: that is why a flagged
/// GET must be either denied or reviewed by hand (<c>get-reviewed-safe.json</c>), never silently ignored.
/// </summary>
internal sealed partial class GetWriteScanner
{
    private static readonly HashSet<string> WriteWords = new(StringComparer.Ordinal)
    {
        "Claim", "Insert", "Update", "Upsert", "Delete", "Remove", "Save", "Write", "Create", "Set", "Publish", "Send",
        "Enqueue", "Store", "Exchange", "Replace", "Upload", "Persist", "Increment", "Register", "Record", "Audit",
        "Add", "Mark", "Append", "Put", "Touch", "Ensure", "Seed", "Provision", "Generate", "Rotate", "Refresh", "Consume", "Push",
        "Cancel", "Trigger",
    };

    /// <summary>In-memory or builder calls that only look like writes.</summary>
    private static readonly HashSet<string> IgnoredCalls = new(StringComparer.Ordinal)
    {
        "Remove", "RemoveAt", "RemoveAll", "RemoveWhere", "RemoveRange", "SetEquals", "CreateScope", "CreateLogger", "CreateClient",
        "CreateErrorResponse", "CreateInstance", "CreateDirectory", "CreateText", "WriteLine", "SetProperty", "WriteTo",
        "WriteString", "WriteStartObject", "WriteEndObject", "WriteStartArray", "WriteEndArray", "WritePropertyName",
        "WriteStringValue", "WriteNumberValue", "WriteBooleanValue", "WriteNullValue", "WriteValue", "WriteObject",
        "CreateBuilder", "CreateInstanceAsync", "SetResult", "SetException", "SetCancel", "SetDefault", "SetValue",
        // Response builders, string and collection helpers and static factories: in-memory only.
        "ToHashSet", "SetSuccess", "SetErrorMessage", "SetHttpStatusCode", "SetFile", "SetFileCacheHeaders", "SetIfAbsent",
        "RemoveHidden", "StoreKey", "Replace", "Create", "CreateLazy", "CreateSftpClient", "Set",
        // In-memory builders and collection/date/string helpers that the new words (Add, Append, Ensure, Cancel, Trigger) catch.
        "Add", "AddRange", "AddDays", "AddHours", "AddMinutes", "AddSeconds", "AddMilliseconds", "AddTicks", "AddMonths", "AddYears",
        "Append", "AppendLine", "AppendFormat", "AppendStage", "EnsureMayAccess", "EnsureUnconfined", "EnsureDirectory", "CancelAfter",
        "IsValidSeed", "ActionTriggerRowsAsync", "ActionTriggerDiffers", "AppendEscaped", "SetSuccessMessage",
        // Parser line consumer (SandboxOutputParser) and an in-memory flag set from a catalog read: no store write.
        "Consume", "MarkLiveAsync",
        // Index only: creates missing indexes (no data). A unique index is a schema change and is called out by hand.
        "EnsureIndexes", "EnsureIndexesAsync",
    };

    /// <summary>Generic names that collide with unrelated definitions; their bodies are not followed.</summary>
    private static readonly HashSet<string> NotFollowed = new(StringComparer.Ordinal)
    {
        "Select", "Where", "Apply", "From", "Normalize", "Project", "ServiceContext", "ToHashSet", "Validate",
    };

    private readonly string _root;
    private readonly Dictionary<string, Dictionary<string, List<string>>> _scopes = new();
    private readonly Dictionary<string, string[]> _controllerFiles = new();

    public GetWriteScanner(string repoRoot) => _root = repoRoot;

    public IReadOnlyList<ScanResult> Scan(IEnumerable<SnapshotEntry> snapshot) =>
        snapshot.Where(e => e.Method == "GET" && e.Template.StartsWith("api/", StringComparison.OrdinalIgnoreCase)).Select(Scan).ToList();

    private ScanResult Scan(SnapshotEntry entry)
    {
        var (file, className, scope) = Locate(entry);
        if (file is null)
        {
            return new ScanResult(entry, false, [], []);
        }

        var methods = ActionBodies(file, className, entry.Template);
        if (methods.Count == 0)
        {
            return new ScanResult(entry, false, [], []);
        }

        var index = Index(scope);
        var evidence = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (name, body) in methods)
        {
            foreach (var flagged in Flagged(body))
            {
                evidence.Add($"{name} -> {flagged}");
            }

            foreach (var call1 in Calls(body).Where(c => index.ContainsKey(c) && !NotFollowed.Contains(c)).Distinct())
            {
                foreach (var body1 in index[call1])
                {
                    foreach (var flagged in Flagged(body1))
                    {
                        evidence.Add($"{name} -> {call1} -> {flagged}");
                    }

                    foreach (var call2 in Calls(body1).Where(c => index.ContainsKey(c) && c != call1 && !NotFollowed.Contains(c)).Distinct())
                    {
                        foreach (var body2 in index[call2])
                        {
                            foreach (var flagged in Flagged(body2))
                            {
                                evidence.Add($"{name} -> {call1} -> {call2} -> {flagged}");
                            }
                        }
                    }
                }
            }
        }

        return new ScanResult(entry, true, methods.Select(m => m.Name).ToList(), evidence.ToList());
    }

    private (string? File, string ClassName, string Scope) Locate(SnapshotEntry entry)
    {
        // source: "blocks-data/server/Api/Controllers/Storage/FilesController.cs (FileController)"
        var match = SourcePattern().Match(entry.Source);
        if (!match.Success)
        {
            return (null, string.Empty, string.Empty);
        }

        var repo = match.Groups[1].Value;
        var fileName = match.Groups[2].Value;
        var importScope = Path.Combine(_root, "import", repo);
        foreach (var scope in new[] { importScope, Path.Combine(_root, "server", "src") })
        {
            if (!Directory.Exists(scope))
            {
                continue;
            }

            var found = Directory.GetFiles(scope, fileName, SearchOption.AllDirectories).Where(IsProduction)
                .Where(f => f.Contains("Controllers", StringComparison.Ordinal) || f.Contains("MailBoxSync", StringComparison.Ordinal)).ToList();
            if (found.Count > 0)
            {
                return (found[0], match.Groups[3].Value, scope);
            }
        }

        return (null, string.Empty, string.Empty);
    }

    private static bool IsProduction(string path)
    {
        var p = path.Replace('\\', '/');
        return !p.Contains("/bin/", StringComparison.Ordinal) && !p.Contains("/obj/", StringComparison.Ordinal)
            && !p.Contains("/tests/", StringComparison.OrdinalIgnoreCase) && !p.Contains("XUnitTest", StringComparison.Ordinal)
            && !p.EndsWith("Tests.cs", StringComparison.Ordinal);
    }

    /// <summary>The bodies of the GET actions of one controller class that serve this template.</summary>
    private List<(string Name, string Body)> ActionBodies(string file, string className, string template)
    {
        if (!_controllerFiles.TryGetValue(file, out var lines))
        {
            lines = File.ReadAllLines(file);
            _controllerFiles[file] = lines;
        }

        var text = string.Join('\n', lines);
        var classStart = Regex.Match(text, @"\bclass\s+" + Regex.Escape(className) + @"\b");
        if (!classStart.Success)
        {
            return [];
        }

        var nextClass = Regex.Match(text[(classStart.Index + 5)..], @"\n\s*(?:public|internal)\s+(?:sealed\s+|abstract\s+|partial\s+)*class\s+\w+");
        var region = nextClass.Success ? text.Substring(classStart.Index, nextClass.Index + 5) : text[classStart.Index..];
        var last = template.Split('/').Last(s => !s.StartsWith('{'));
        var classRoute = ClassRoute(text, classStart.Index, className);
        var constants = Constants().Matches(region).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);
        var result = new List<(string, string)>();
        foreach (Match m in MethodWithAttributes().Matches(region))
        {
            var attributes = m.Groups["attrs"].Value;
            if (!attributes.Contains("[HttpGet", StringComparison.Ordinal) && !AcceptsGet().IsMatch(attributes))
            {
                continue;
            }

            var name = m.Groups["name"].Value;
            var routes = HttpGetRoute().Matches(attributes)
                .Select(r => r.Groups[1].Success ? r.Groups[1].Value : constants.GetValueOrDefault(r.Groups[2].Value, string.Empty))
                .Concat(VerbsRoute().Matches(attributes).Select(r => r.Groups[1].Value))
                .Select(r => (r.StartsWith("~/", StringComparison.Ordinal) ? r[2..] : r).Trim('/')).ToList();
            var byName = name.Replace("Async", string.Empty, StringComparison.Ordinal).Equals(last.Replace("-", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
            var byRoute = routes.Any(r => r.Length > 0 && template.EndsWith(r, StringComparison.OrdinalIgnoreCase));
            // A root [HttpGet] (no template of its own) serves the controller's own route, whatever the method is called.
            var byRoot = routes.All(r => r.Length == 0) && classRoute is not null && template.Equals("api/" + classRoute, StringComparison.OrdinalIgnoreCase);
            if (byName || byRoute || byRoot)
            {
                var body = Body(region, m.Index + m.Length - 1);
                result.Add((name, body));
            }
        }

        return result;
    }

    /// <summary>The controller's <c>[Route("...")]</c> with <c>[controller]</c> filled in; null when it uses <c>[action]</c> or has none.</summary>
    private static string? ClassRoute(string text, int classIndex, string className)
    {
        var before = text[..classIndex];
        var start = before.LastIndexOf("\n}", StringComparison.Ordinal);
        var m = ClassRouteAttribute().Matches(before[(start < 0 ? 0 : start)..]).LastOrDefault();
        if (m is null || m.Groups[1].Value.Contains("[action]", StringComparison.Ordinal))
        {
            return null;
        }

        var controller = className.EndsWith("Controller", StringComparison.Ordinal) ? className[..^"Controller".Length] : className;
        return m.Groups[1].Value.Replace("[controller]", controller, StringComparison.Ordinal).Trim('/');
    }

    /// <summary>From the opening "(" of the parameter list: the body after it, brace-matched, or an expression body up to its semicolon.</summary>
    private static string Body(string text, int openParen)
    {
        var depth = 0;
        var i = openParen;
        for (; i < text.Length; i++)
        {
            if (text[i] == '(')
            {
                depth++;
            }
            else if (text[i] == ')' && --depth == 0)
            {
                break;
            }
        }

        var rest = i + 1;
        var brace = text.IndexOf('{', rest);
        var arrow = text.IndexOf("=>", rest, StringComparison.Ordinal);
        var semi = text.IndexOf(';', rest);
        if (brace < 0 && arrow < 0)
        {
            return string.Empty;
        }

        if (semi >= 0 && (brace < 0 || semi < brace) && (arrow < 0 || semi < arrow))
        {
            return string.Empty;
        }

        if (arrow >= 0 && (brace < 0 || arrow < brace))
        {
            var end = text.IndexOf(';', arrow);
            return text[arrow..(end < 0 ? text.Length : end)];
        }

        var braces = 0;
        var sb = new StringBuilder();
        for (var j = brace; j < text.Length; j++)
        {
            sb.Append(text[j]);
            if (text[j] == '{')
            {
                braces++;
            }
            else if (text[j] == '}' && --braces == 0)
            {
                break;
            }
        }

        return sb.ToString();
    }

    private Dictionary<string, List<string>> Index(string scope)
    {
        if (_scopes.TryGetValue(scope, out var index))
        {
            return index;
        }

        index = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(scope, "*.cs", SearchOption.AllDirectories).Where(IsProduction))
        {
            string text;
            try
            {
                text = File.ReadAllText(file);
            }
            catch (IOException)
            {
                continue;
            }

            foreach (Match m in MethodDeclaration().Matches(text))
            {
                var name = m.Groups["name"].Value;
                var body = Body(text, m.Index + m.Length - 1);
                if (body.Length == 0)
                {
                    continue;
                }

                if (!index.TryGetValue(name, out var list))
                {
                    index[name] = list = [];
                }

                list.Add(body);
            }
        }

        _scopes[scope] = index;
        return index;
    }

    private static IEnumerable<string> Calls(string body) =>
        CallName().Matches(StripComments(body)).Where(m => !StripComments(body).AsSpan(Math.Max(0, m.Index - 4), Math.Min(4, m.Index)).EndsWith("new ")).Select(m => m.Groups[1].Value);

    private static string StripComments(string body) =>
        Regex.Replace(body, @"/\*.*?\*/|(?<!:)//[^\n]*", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> Flagged(string body) =>
        Calls(body).Where(c => !IgnoredCalls.Contains(c) && Words(c).Any(WriteWords.Contains)).Distinct();

    private static IEnumerable<string> Words(string name) =>
        Regex.Matches(name, "[A-Z][a-z0-9]*").Select(m => m.Value);

    [GeneratedRegex(@"^(blocks-\w+)/.*/([\w.]+\.cs) \((\w+)\)$")]
    private static partial Regex SourcePattern();

    [GeneratedRegex(@"(?<attrs>(?:[ \t]*\[[^\n]*\][ \t]*\n)+)[ \t]*public\s+(?:static\s+|async\s+|virtual\s+|override\s+)*[\w<>\[\],\.\?\s\(\)]+?\s+(?<name>\w+)\s*\(")]
    private static partial Regex MethodWithAttributes();

    [GeneratedRegex("\\[HttpGet(?:\\((?:\"([^\"]*)\"|(\\w+))[^\\)]*\\))?")]
    private static partial Regex HttpGetRoute();

    [GeneratedRegex(@"\[Route\(""([^""]*)""\)\]")]
    private static partial Regex ClassRouteAttribute();

    [GeneratedRegex(@"\[AcceptVerbs\([^\]]*""GET""")]
    private static partial Regex AcceptsGet();

    [GeneratedRegex(@"Route\s*=\s*""([^""]*)""")]
    private static partial Regex VerbsRoute();

    [GeneratedRegex(@"const\s+string\s+(\w+)\s*=\s*""([^""]*)""\s*;")]
    private static partial Regex Constants();

    [GeneratedRegex(@"^[ \t]*(?:public|internal|private|protected)\s+(?:static\s+|async\s+|virtual\s+|override\s+|sealed\s+|new\s+)*[\w<>\[\],\.\?\s\(\)]+?\s+(?<name>[A-Z]\w*)\s*(?:<[^>\n]*>)?\s*\(", RegexOptions.Multiline)]
    private static partial Regex MethodDeclaration();

    [GeneratedRegex(@"\b([A-Z]\w*)\s*(?:<[^<>()\n]*>)?\s*\(")]
    private static partial Regex CallName();
}
