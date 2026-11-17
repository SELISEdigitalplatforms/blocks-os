using System.Text;
using System.Text.Json;

namespace CompatReplay;

public sealed record BuildResult(IReadOnlyList<ReplayRequest> Requests, IReadOnlyList<UsageEntry> UnmatchedUsage);

/// <summary>
/// Turns the endpoint snapshots into a starter corpus: one request per (method, route), the old URL as served today and
/// the new URL under <c>api/&lt;area&gt;/</c>, route parameters filled with fixtures, writes given a body. Per area it
/// adds probes for the accepted differences (unknown path, wrong verb) and the console root.
/// </summary>
public static class CorpusBuilder
{
    private static readonly string[] ReadWords = ["Get", "Gets", "List", "Query", "Search", "Count", "Find", "Exists"];

    private static readonly string[] WriteWords =
    [
        "Create", "Update", "Delete", "Remove", "Set", "Add", "Save", "Insert", "Upsert", "Or", "Reset", "Send", "Run",
        "Start", "Cancel", "Execute", "Invoke", "Publish", "Restore", "Clear", "Import", "Sync", "Trigger", "Write",
    ];

    public static IReadOnlyList<SnapshotEntry> LoadSnapshot(string directory) =>
        Directory.GetFiles(directory, "*.json").Order(StringComparer.Ordinal)
            .SelectMany(f => JsonSerializer.Deserialize<List<SnapshotEntry>>(File.ReadAllText(f), Corpus.Options) ?? [])
            .ToList();

    public static BuildResult Build(IReadOnlyList<SnapshotEntry> snapshot, CorpusFixtures? fixtures, IReadOnlyList<UsageEntry>? usage)
    {
        fixtures ??= CorpusFixtures.None;
        var requests = new List<ReplayRequest>();
        var usedRows = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in snapshot.OrderBy(e => e.Area, StringComparer.Ordinal).ThenBy(e => e.Template, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Method, StringComparer.Ordinal))
        {
            var key = $"{entry.Method} {entry.Area} {entry.Template}";
            var tags = new List<string> { "snapshot" };
            if (entry.Anonymous)
            {
                tags.Add("anonymous");
            }

            tags.AddRange((usage ?? []).Where(u => IsRow(u, entry)).Select(u => $"client:{u.Client}").Distinct(StringComparer.OrdinalIgnoreCase));
            if (usage is not null && usage.Any(u => IsRow(u, entry)))
            {
                usedRows.Add(key);
            }

            var manual = entry.Area == "logic" && entry.Template.Equals("SesEvents/Receive", StringComparison.OrdinalIgnoreCase);
            if (manual)
            {
                // Needs a signed SNS message; checked by hand (design 11.1: SES check).
                tags.Add("manual");
            }

            var mutates = fixtures.Mutates.TryGetValue(key, out var overridden) ? overridden : Mutates(entry.Method, entry.Template);
            var headers = new Dictionary<string, string>();
            byte[]? body = null;
            if (entry.Method is "POST" or "PUT" or "PATCH")
            {
                headers["Content-Type"] = "application/json";
                body = fixtures.Bodies.TryGetValue(key, out var fixture)
                    ? Encoding.UTF8.GetBytes(fixture?.ToJsonString() ?? "{}")
                    : "{}"u8.ToArray();
            }

            requests.Add(new ReplayRequest(
                entry.Area,
                entry.Method,
                "/" + RouteTemplates.Fill(entry.Template, fixtures.Params),
                "/" + RouteTemplates.Fill(RouteTemplates.NewTemplate(entry.Area, entry.Template), fixtures.Params),
                headers,
                body,
                mutates,
                tags));
        }

        foreach (var area in snapshot.Select(e => e.Area).Distinct().Order(StringComparer.Ordinal))
        {
            requests.AddRange(Probes(area, snapshot.Where(e => e.Area == area).ToList()));
        }

        var unmatched = (usage ?? []).Where(u => !snapshot.Any(e => IsRow(u, e))).ToList();
        return new BuildResult(requests, unmatched);
    }

    private static bool IsRow(UsageEntry usage, SnapshotEntry entry) =>
        usage.Area.Equals(entry.Area, StringComparison.OrdinalIgnoreCase)
        && usage.Method.Equals(entry.Method, StringComparison.OrdinalIgnoreCase)
        && usage.Template.Equals(entry.Template, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<ReplayRequest> Probes(string area, IReadOnlyList<SnapshotEntry> entries)
    {
        yield return new ReplayRequest(area, "GET", "/api/compat-unknown-path", $"/api/{area}/compat-unknown-path", new Dictionary<string, string>(), null, false, ["probe", "unknown-path"]);

        var wrongVerb = entries
            .Where(e => e.Method == "GET" && e.Template.StartsWith("api/", StringComparison.OrdinalIgnoreCase) && !e.Template.Contains('{'))
            .Where(e => entries.Count(o => o.Template.Equals(e.Template, StringComparison.OrdinalIgnoreCase)) == 1)
            .OrderBy(e => e.Template, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (wrongVerb is not null)
        {
            // No PUT exists on this path, so nothing is written whichever side answers.
            yield return new ReplayRequest(area, "PUT", "/" + wrongVerb.Template, "/" + RouteTemplates.NewTemplate(area, wrongVerb.Template), new Dictionary<string, string>(), null, false, ["probe", "wrong-verb"]);
        }

        yield return new ReplayRequest(area, "GET", "/", "/", new Dictionary<string, string> { ["Accept"] = "text/html" }, null, false, ["probe", "console"]);
    }

    /// <summary>
    /// A request mutates unless it is a GET, HEAD or OPTIONS, or a POST whose action name starts with a read word
    /// (Get, List, Query, Search, Count, Find, Exists) and holds no write word. Unknown names count as mutating, so a
    /// mistake only skips a read; fixtures can override either way.
    /// </summary>
    public static bool Mutates(string method, string template)
    {
        if (method is "GET" or "HEAD" or "OPTIONS")
        {
            return false;
        }

        if (method != "POST")
        {
            return true;
        }

        var last = template.Split('/').LastOrDefault(s => s.Length > 0 && !s.StartsWith('{')) ?? string.Empty;
        var words = Words(last);
        return words.Count == 0 || !ReadWords.Contains(words[0], StringComparer.OrdinalIgnoreCase)
            || words.Skip(1).Any(w => WriteWords.Contains(w, StringComparer.OrdinalIgnoreCase));
    }

    private static List<string> Words(string segment)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        foreach (var c in segment)
        {
            if (c is '-' or '_' or '.')
            {
                Flush();
            }
            else
            {
                if (char.IsUpper(c))
                {
                    Flush();
                }

                current.Append(c);
            }
        }

        Flush();
        return words;

        void Flush()
        {
            if (current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }
        }
    }
}
