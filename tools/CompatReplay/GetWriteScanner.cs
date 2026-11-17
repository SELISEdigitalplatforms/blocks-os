using System.Text;
using System.Text.RegularExpressions;

namespace CompatReplay;

/// <summary>One GET snapshot endpoint and the write-like calls found behind it.</summary>
internal sealed record ScanResult(SnapshotEntry Entry, bool Resolved, IReadOnlyList<string> Methods, IReadOnlyList<string> Evidence, IReadOnlyList<string>? Reached = null, string? File = null)
{
    /// <summary>The definitions of EnsureIndexes* and MarkLiveAsync the action reaches at any depth, as <c>Name@relative/file.cs</c>.</summary>
    public IReadOnlyList<string> DeepHits => Reached ?? [];
}

/// <summary>
/// Looks for GET actions that write. For every GET entry of the snapshot it finds the controller action in
/// <c>server/src</c> (the merged code, which answers the replay), then follows the calls it makes into service and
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

    /// <summary>
    /// Generic in-memory names (collection, string, date and JSON writer calls, static factories) that collide with store
    /// methods of the same name. Ignored only when called on a receiver that is clearly not a store; a bare call counts.
    /// </summary>
    private static readonly HashSet<string> IgnoredCalls = new(StringComparer.Ordinal)
    {
        "Remove", "RemoveAt", "RemoveAll", "RemoveWhere", "RemoveRange", "SetEquals", "CreateScope", "CreateLogger", "CreateClient",
        "CreateInstance", "CreateDirectory", "CreateText", "WriteLine", "SetProperty", "WriteTo",
        "WriteString", "WriteStartObject", "WriteEndObject", "WriteStartArray", "WriteEndArray", "WritePropertyName",
        "WriteStringValue", "WriteNumberValue", "WriteBooleanValue", "WriteNullValue", "WriteValue", "WriteObject",
        "CreateBuilder", "CreateInstanceAsync", "SetResult", "SetException", "SetCancel", "SetDefault", "SetValue",
        "ToHashSet", "Replace", "Create", "Set",
        "Add", "AddRange", "AddDays", "AddHours", "AddMinutes", "AddSeconds", "AddMilliseconds", "AddTicks", "AddMonths", "AddYears",
        "Append", "AppendLine", "AppendFormat", "CancelAfter",
        // Parser line consumer (SandboxOutputParser): no store write.
        "Consume",
        // Not here on purpose: MarkLiveAsync (UilmStoredFileRepository.MarkLiveAsync runs UpdateManyAsync) and EnsureIndexes*
        // (creates indexes lazily on first use, a schema change on shared data). Calls to them are always flagged.
    };

    /// <summary>
    /// Project helpers with distinctive names (response builders, key builders, string helpers) that only look like writes.
    /// Safe to call bare, since the name is theirs alone; on a store-like receiver they are still flagged.
    /// </summary>
    private static readonly HashSet<string> IgnoredHelpers = new(StringComparer.Ordinal)
    {
        "SetSuccess", "SetErrorMessage", "SetHttpStatusCode", "SetFile", "SetFileCacheHeaders", "SetIfAbsent", "SetSuccessMessage",
        "CreateErrorResponse", "CreateLazy", "CreateSftpClient", "RemoveHidden", "StoreKey", "AppendStage", "AppendEscaped",
        "EnsureMayAccess", "EnsureUnconfined", "EnsureDirectory", "IsValidSeed", "ActionTriggerRowsAsync", "ActionTriggerDiffers",
    };

    /// <summary>
    /// A receiver whose name says it is a store. An ignored name called on one of these, or called with no receiver at all,
    /// is not ignored.
    /// </summary>
    internal static readonly Regex StoreReceiver = new("repo|store|collection|db|database|context|cache|ledger|publisher", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>One call in a body: its name and the dotted receiver chain before it (null when there is none, or it is this/base).</summary>
    internal sealed record CallSite(string Name, string? Receiver);

    internal static bool IsHelperName(string name) => IgnoredHelpers.Contains(name);

    internal static bool IsIgnoredName(string name) => IgnoredCalls.Contains(name) || IgnoredHelpers.Contains(name);

    /// <summary>A generic in-memory name on a receiver that is clearly not a store, or a distinctive helper name. A bare generic call, this./base. and store-like receivers are never ignored.</summary>
    internal static bool IsIgnored(CallSite call) =>
        call.Receiver is null
            ? IgnoredHelpers.Contains(call.Name)
            : (IgnoredCalls.Contains(call.Name) || IgnoredHelpers.Contains(call.Name)) && !StoreReceiver.IsMatch(call.Receiver);

    /// <summary>The write-like calls of a body, after the ignore rule.</summary>
    internal static IReadOnlyList<string> FlaggedCalls(string body) => Flagged(body).ToList();

    /// <summary>Every call of a source text with its receiver, comments removed.</summary>
    internal static IEnumerable<CallSite> CallsOf(string text) => CallSites(text);

    /// <summary>
    /// Generic names that collide with unrelated definitions; their bodies are not followed. The list is by name for all
    /// of server/src, so a name goes here only when no definition of it can lead a GET to a write. <c>Resolve</c> is not
    /// here on purpose: <c>ProxyRouteResolver</c>, <c>NodeExecutorRegistry</c>, <c>ActionNotificationNode</c>,
    /// <c>AlertRecipientMonitorWriter</c> and others define one that a GET may reach. Code that no GET can reach (the
    /// routing middleware's <c>LegacyOsRouteResolver.ResolveWithTail</c>) takes a distinct name instead of hiding every
    /// <c>Resolve</c>.
    /// </summary>
    private static readonly HashSet<string> NotFollowed = new(StringComparer.Ordinal)
    {
        "Select", "Where", "Apply", "From", "Normalize", "Project", "ServiceContext", "ToHashSet", "Validate",
    };

    private readonly string _root;
    private readonly Dictionary<string, Dictionary<string, List<string>>> _scopes = new();
    private readonly Dictionary<string, Dictionary<string, List<(string File, string Body)>>> _defs = new();
    private readonly Dictionary<string, Dictionary<string, HashSet<string>>> _types = new();
    private readonly Dictionary<string, Dictionary<string, HashSet<string>>> _implementors = new();
    private readonly Dictionary<string, Dictionary<string, string>> _typeMaps = new();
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

        return new ScanResult(entry, true, methods.Select(m => m.Name).ToList(), evidence.ToList(), DeepReach(scope, file, methods), file);
    }

    /// <summary>
    /// Index creation (EnsureIndexes*) is lazy, on first use, and a unique index is a schema change on shared data;
    /// UilmStoredFileRepository.MarkLiveAsync runs UpdateManyAsync. Whichever depth a GET reaches them at, it is listed.
    /// </summary>
    private static readonly Regex DeepNames = new(@"^(EnsureIndexes\w*|MarkLiveAsync)$", RegexOptions.CultureInvariant);

    private const int DeepDepth = 10;

    /// <summary>Appended to a deep hit whose EnsureIndexes* body creates a unique index.</summary>
    internal const string UniqueMarker = "#unique";

    /// <summary>
    /// Follows calls to any depth. A bare call goes to the definitions in its own file. <c>_repo.Method()</c> goes to the
    /// type the field, parameter or local <c>_repo</c> is declared with (an interface goes to the classes that implement it);
    /// a type from outside the scope (a driver, the BCL) has no body to follow. Anything else (a chain of calls, a
    /// <c>var</c> local) falls back to every definition of that name in the scope, which over-approximates.
    /// </summary>
    private List<string> DeepReach(string scope, string controllerFile, List<(string Name, string Body)> actions)
    {
        _ = Index(scope);
        var defs = _defs[scope];
        var hits = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<(string, string)>();
        var queue = new Queue<(string File, string Body, int Depth)>(actions.Select(a => (controllerFile, a.Body, 0)));
        while (queue.Count > 0)
        {
            var (file, body, depth) = queue.Dequeue();
            foreach (var call in CallSites(body).Distinct())
            {
                if (!defs.TryGetValue(call.Name, out var candidates))
                {
                    if (DeepNames.IsMatch(call.Name))
                    {
                        hits.Add($"{call.Name}@?");
                    }

                    continue;
                }

                foreach (var def in Resolve(scope, file, call, candidates))
                {
                    if (DeepNames.IsMatch(call.Name))
                    {
                        hits.Add($"{call.Name}@{Path.GetRelativePath(_root, def.File).Replace('\\', '/')}{(UniqueIndex().IsMatch(def.Body) ? UniqueMarker : string.Empty)}");
                    }
                    else if (depth < DeepDepth && !NotFollowed.Contains(call.Name) && seen.Add((def.File, call.Name + ":" + def.Body.GetHashCode(StringComparison.Ordinal))))
                    {
                        queue.Enqueue((def.File, def.Body, depth + 1));
                    }
                }
            }
        }

        return hits.ToList();
    }

    private IEnumerable<(string File, string Body)> Resolve(string scope, string file, CallSite call, List<(string File, string Body)> candidates)
    {
        if (call.Receiver is null)
        {
            var local = candidates.Where(d => d.File == file).ToList();
            return local.Count > 0 ? local : candidates;
        }

        if (Regex.IsMatch(call.Receiver, @"^_?\w+$"))
        {
            if (TypeMap(scope, file).TryGetValue(call.Receiver, out var type))
            {
                var typeFiles = TypeFiles(scope, type);
                if (typeFiles.Count == 0)
                {
                    return [];
                }

                var typed = candidates.Where(d => typeFiles.Contains(d.File)).ToList();
                return typed.Count > 0 ? typed : candidates;
            }
        }

        return candidates;
    }

    private HashSet<string> TypeFiles(string scope, string type)
    {
        _ = Index(scope);
        var files = new HashSet<string>(StringComparer.Ordinal);
        if (_types[scope].TryGetValue(type, out var defined))
        {
            files.UnionWith(defined);
        }

        if (_implementors[scope].TryGetValue(type, out var implementing))
        {
            files.UnionWith(implementing);
        }

        return files;
    }

    /// <summary>Identifier to declared type for a file, with the fields of the base classes it derives from in the same scope.</summary>
    private Dictionary<string, string> TypeMap(string scope, string file, int depth = 0)
    {
        if (_typeMaps.TryGetValue(file, out var map))
        {
            return map;
        }

        map = new Dictionary<string, string>(StringComparer.Ordinal);
        _typeMaps[file] = map;
        var text = StripComments(File.ReadAllText(file));
        if (depth < 3)
        {
            foreach (Match t in TypeDeclaration().Matches(text))
            {
                foreach (Match baseType in Regex.Matches(t.Groups["bases"].Value, @"\b([A-Z]\w*)"))
                {
                    if (_types[scope].TryGetValue(baseType.Groups[1].Value, out var baseFiles))
                    {
                        foreach (var baseFile in baseFiles.Where(f => f != file))
                        {
                            foreach (var (key, value) in TypeMap(scope, baseFile, depth + 1))
                            {
                                map[key] = value;
                            }
                        }
                    }
                }
            }
        }

        foreach (Match m in Declaration().Matches(text))
        {
            map[m.Groups["name"].Value] = m.Groups["type"].Value;
        }

        foreach (Match m in PropertyDeclaration().Matches(text))
        {
            map[m.Groups["name"].Value] = m.Groups["type"].Value;
        }

        return map;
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
        // Every area is folded into server/src, which is the code that answers the replay: scan only that (an old copy
        // under import/ may keep a controller whose services are gone, and the scan would stop at the controller body).
        foreach (var scope in new[] { Path.Combine(_root, "server", "src") })
        {
            if (!Directory.Exists(scope))
            {
                continue;
            }

            // In server/src, several areas have a controller of the same file name (os's and logic's ActionsController):
            // the one in the repo's own area folder (Controllers/Logic for blocks-logic) comes first.
            var areaFolder = "/Controllers/" + AreaFolder(repo) + "/";
            var found = Directory.GetFiles(scope, fileName, SearchOption.AllDirectories).Where(IsProduction)
                .Where(f => f.Contains("Controllers", StringComparison.Ordinal) || f.Contains("MailBoxSync", StringComparison.Ordinal))
                .OrderBy(f => f.Replace('\\', '/').Contains(areaFolder, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ToList();
            if (found.Count > 0)
            {
                return (found[0], match.Groups[3].Value, scope);
            }
        }

        return (null, string.Empty, string.Empty);
    }

    /// <summary>The Api's controller folder of an old repo: <c>blocks-logic</c> is <c>Logic</c>.</summary>
    private static string AreaFolder(string repo) => repo.StartsWith("blocks-", StringComparison.Ordinal) ? repo["blocks-".Length..] : repo;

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
        var defs = new Dictionary<string, List<(string File, string Body)>>(StringComparer.Ordinal);
        _defs[scope] = defs;
        var types = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var implementors = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        _types[scope] = types;
        _implementors[scope] = implementors;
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

            foreach (Match t in TypeDeclaration().Matches(text))
            {
                var typeName = t.Groups["name"].Value;
                if (!types.TryGetValue(typeName, out var typeFiles))
                {
                    types[typeName] = typeFiles = [];
                }

                typeFiles.Add(file);
                foreach (Match baseType in Regex.Matches(t.Groups["bases"].Value, @"\b([A-Z]\w*)"))
                {
                    if (!implementors.TryGetValue(baseType.Groups[1].Value, out var implementing))
                    {
                        implementors[baseType.Groups[1].Value] = implementing = [];
                    }

                    implementing.Add(file);
                }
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
                if (!defs.TryGetValue(name, out var defList))
                {
                    defs[name] = defList = [];
                }

                defList.Add((file, body));
            }
        }

        _scopes[scope] = index;
        return index;
    }

    private static IEnumerable<string> Calls(string body) => CallSites(body).Select(c => c.Name);

    private static IEnumerable<CallSite> CallSites(string body)
    {
        var text = StripComments(body);
        foreach (Match m in CallName().Matches(text))
        {
            var start = m.Groups[1].Index;
            if (start >= 4 && text.AsSpan(start - 4, 4).EndsWith("new "))
            {
                continue;
            }

            yield return new CallSite(m.Groups[1].Value, ReceiverBefore(text, start));
        }
    }

    /// <summary>The dotted chain (calls, generics and indexers included) right before <paramref name="nameStart"/>, or null when the name is bare, or after this./base.</summary>
    private static string? ReceiverBefore(string text, int nameStart)
    {
        var i = nameStart - 1;
        while (i >= 0 && char.IsWhiteSpace(text[i]))
        {
            i--;
        }

        if (i < 0 || text[i] != '.')
        {
            return null;
        }

        var end = i;
        if (end > 0 && text[end - 1] == '?')
        {
            end--;
        }

        var j = end - 1;
        var depth = 0;
        for (; j >= 0; j--)
        {
            var c = text[j];
            if (c is ')' or ']' or '>')
            {
                depth++;
            }
            else if (c is '(' or '[' or '<')
            {
                if (depth == 0)
                {
                    break;
                }

                depth--;
            }
            else if (depth == 0 && !(char.IsLetterOrDigit(c) || c is '_' or '.' or '?' || char.IsWhiteSpace(c)))
            {
                break;
            }
            else if (depth == 0 && char.IsWhiteSpace(c) && !(j > 0 && text[j - 1] == '.') && !(j + 1 < end && text[j + 1] == '.'))
            {
                break;
            }
        }

        var chain = LastCallName(text[(j + 1)..end].Trim());
        return chain.Length == 0 || chain is "this" or "base" ? null : chain;
    }

    /// <summary>A chain that ends in a call or indexer is judged by that call's name (<c>db.GetCollection&lt;T&gt;("x")</c> is "GetCollection"); a plain dotted chain is kept whole.</summary>
    private static string LastCallName(string chain)
    {
        while (chain.Length > 0 && chain[^1] is ')' or ']')
        {
            var close = chain[^1];
            var open = close == ')' ? '(' : '[';
            var depth = 0;
            var k = chain.Length - 1;
            for (; k >= 0; k--)
            {
                if (chain[k] == close)
                {
                    depth++;
                }
                else if (chain[k] == open && --depth == 0)
                {
                    break;
                }
            }

            chain = k <= 0 ? string.Empty : chain[..k].TrimEnd();
            if (close == ')')
            {
                chain = Regex.Replace(chain, @"<[^<>]*(?:<[^<>]*>[^<>]*)*>$", string.Empty).TrimEnd();
                var m = Regex.Match(chain, @"\w+$");
                return m.Success ? m.Value : string.Empty;
            }
        }

        return chain;
    }

    private static string StripComments(string body) =>
        Regex.Replace(body, @"/\*.*?\*/|(?<!:)//[^\n]*", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> Flagged(string body) =>
        CallSites(body).Where(c => !IsIgnored(c) && Words(c.Name).Any(WriteWords.Contains)).Select(c => c.Name).Distinct();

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

    [GeneratedRegex(@"\bUnique\s*=\s*true\b")]
    private static partial Regex UniqueIndex();

    [GeneratedRegex(@"\b(?:class|interface|record|struct)\s+(?<name>[A-Z]\w*)(?:<[^>\n]*>)?(?:\([^)]*\))?\s*(?::\s*(?<bases>[^{;\n]*))?")]
    private static partial Regex TypeDeclaration();

    [GeneratedRegex(@"\b(?<type>[A-Z]\w*)(?:<[^<>;()]*>)?\??\s+(?<name>[A-Z]\w*)\s*(?:=>|\{\s*get)")]
    private static partial Regex PropertyDeclaration();

    [GeneratedRegex(@"\b(?<type>[A-Z]\w*)(?:<[^<>;()]*(?:<[^<>;()]*>[^<>;()]*)*>)?\??\s+(?<name>_?[a-z]\w*)\s*(?=[;,)=]|\r?\n)")]
    private static partial Regex Declaration();
}
