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
    public static IReadOnlyList<SnapshotEntry> LoadSnapshot(string directory) =>
        Directory.GetFiles(directory, "*.json").Order(StringComparer.Ordinal)
            .SelectMany(f => JsonSerializer.Deserialize<List<SnapshotEntry>>(File.ReadAllText(f), Corpus.Options) ?? [])
            .ToList();

    /// <param name="oldHostRules">The old hosts' ingress rules (<see cref="OldHostRules"/>). When given, every route an old
    /// host's ingress sent to another service also gets an <c>entry:gateway</c> row through that host's gateway prefix,
    /// tagged <c>gateway-via:&lt;host&gt;</c> (see <see cref="CrossServiceHosts"/>).</param>
    public static BuildResult Build(IReadOnlyList<SnapshotEntry> snapshot, CorpusFixtures? fixtures, IReadOnlyList<UsageEntry>? usage, ReadAllowlist? readAllowlist = null, IReadOnlySet<string>? unresolvedGets = null, bool denyUnreviewedGets = false, IReadOnlyList<OldHostRule>? oldHostRules = null)
    {
        fixtures ??= CorpusFixtures.None;
        readAllowlist ??= ReadAllowlist.Default;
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

            if (entry.Area == "data" && entry.Template.Equals("api/graph-log/history", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("graph-log-history");
            }

            if (entry.Area == "os" && entry.Template.EndsWith("/GetBlocksServices", StringComparison.OrdinalIgnoreCase))
            {
                tags.Add("log-services");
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

            var mutates = fixtures.Mutates.TryGetValue(key, out var overridden) ? overridden : Mutates(entry.Method, entry.Area, entry.Template, readAllowlist, unresolvedGets, denyUnreviewedGets);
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

            if (entry.Template.StartsWith("api/", StringComparison.OrdinalIgnoreCase))
            {
                var filled = RouteTemplates.Fill(entry.Template[4..], fixtures.Params);
                var carried = tags.Where(t => t is "anonymous" or "graph-log-history" or "log-services").ToList();
                var entryTags = carried.Append("entry:gateway").ToList();
                var gatewayUrl = $"/{entry.Area}/v4/{filled}";
                requests.Add(new ReplayRequest(entry.Area, entry.Method, gatewayUrl, gatewayUrl, headers, body, mutates, entryTags));

                foreach (var host in oldHostRules is null ? [] : CrossServiceHosts(snapshot, entry, "api/" + filled, oldHostRules))
                {
                    var viaUrl = $"/{host}/v4/{filled}";
                    requests.Add(new ReplayRequest(entry.Area, entry.Method, viaUrl, viaUrl, headers, body, mutates,
                        [.. entryTags, "gateway-via:" + host]));
                }

                if (entry.Area != "os" && ServedByLegacyOsPath(snapshot, entry, "api/" + filled))
                {
                    var legacyUrl = "/api/" + filled;
                    requests.Add(new ReplayRequest(entry.Area, entry.Method, legacyUrl, legacyUrl, headers, body, mutates,
                        carried.Append("entry:os-legacy").ToList()));
                }
            }
        }

        foreach (var area in snapshot.Select(e => e.Area).Distinct().Order(StringComparer.Ordinal))
        {
            requests.AddRange(Probes(area, snapshot.Where(e => e.Area == area).ToList(), snapshot));
        }

        foreach (var area in snapshot.Select(e => e.Area).Distinct().Order(StringComparer.Ordinal))
        {
            // Tenant found by host, no x-blocks-key: one read per area through the old host's alias.
            var read = requests.FirstOrDefault(r => r.Area == area && r.Method == "GET" && !r.Mutates
                && r.OldUrl.StartsWith("/api/", StringComparison.Ordinal) && r.Tags!.Contains("snapshot"));
            if (read is not null)
            {
                requests.Add(read with { Tags = ["entry:host-tenant", "no-tenant-key"] });
            }
        }

        var unmatched = (usage ?? []).Where(u => !snapshot.Any(e => IsRow(u, e))).ToList();
        return new BuildResult(requests, unmatched);
    }

    /// <summary>
    /// The Api resolves a legacy os-host path /api/&lt;route&gt; os first, else the single other area that serves it, else os.
    /// True when this non-os entry is the one that path reaches.
    /// </summary>
    private static bool ServedByLegacyOsPath(IReadOnlyList<SnapshotEntry> snapshot, SnapshotEntry entry, string route)
    {
        // LegacyOsRouteResolver leaves a path alone when its first segment after api/ already names an area.
        var first = route.Split('/', StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault();
        if (first is not null && RouteTemplates.Areas.Contains(first, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        var matching = snapshot.Where(e => e.Method == entry.Method && e.Template.StartsWith("api/", StringComparison.OrdinalIgnoreCase)
            && RouteTemplates.Match(e.Template, route) is not null).ToList();
        return !matching.Any(e => e.Area == "os") && matching.Select(e => e.Area).Distinct().Count() == 1;
    }

    /// <summary>
    /// The old hosts whose ingress sent this entry's <paramref name="route"/> to the entry's area: the gateway retarget
    /// sends <c>&lt;host&gt;/v4/&lt;route&gt;</c> to <c>/api/&lt;host&gt;/&lt;route&gt;</c>, and the Api routes it on as that
    /// ingress did (<c>LegacyOsRouteResolver</c>). A host that serves the route itself (any method) keeps it. The os
    /// host: every route the legacy os-host rule sends to this area. Another host: a route under one of its old ingress
    /// rules whose owner is this area (os when os serves it, else the one other area).
    /// </summary>
    private static IEnumerable<string> CrossServiceHosts(IReadOnlyList<SnapshotEntry> snapshot, SnapshotEntry entry, string route, IReadOnlyList<OldHostRule> rules)
    {
        var first = route.Split('/', StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault();
        if (first is null || RouteTemplates.Areas.Contains(first, StringComparer.OrdinalIgnoreCase))
        {
            yield break;
        }

        var matching = snapshot.Where(e => e.Template.StartsWith("api/", StringComparison.OrdinalIgnoreCase)
            && RouteTemplates.Match(e.Template, route) is not null).ToList();
        foreach (var host in RouteTemplates.Areas.Where(a => a != entry.Area))
        {
            if (matching.Any(e => e.Area == host))
            {
                continue; // area routes win
            }

            if (host == "os")
            {
                if (ServedByLegacyOsPath(snapshot, entry, route))
                {
                    yield return host;
                }

                continue;
            }

            var forMethod = matching.Where(e => e.Method == entry.Method && e.Area != host).Select(e => e.Area).Distinct().ToList();
            var owner = forMethod.Contains("os") ? "os"
                : forMethod.Count == 1 ? forMethod[0]
                : forMethod.Count == 2 && forMethod.Contains("logic") ? forMethod.Single(a => a != "logic")
                : null;
            if (owner == entry.Area && OldHostRules.Covers(rules, host, route))
            {
                yield return host;
            }
        }
    }

    private static bool IsRow(UsageEntry usage, SnapshotEntry entry) =>
        usage.Area.Equals(entry.Area, StringComparison.OrdinalIgnoreCase)
        && usage.Method.Equals(entry.Method, StringComparison.OrdinalIgnoreCase)
        && usage.Template.Equals(entry.Template, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<ReplayRequest> Probes(string area, IReadOnlyList<SnapshotEntry> entries, IReadOnlyList<SnapshotEntry> all)
    {
        yield return new ReplayRequest(area, "GET", "/api/compat-unknown-path", $"/api/{area}/compat-unknown-path", new Dictionary<string, string>(), null, false, ["probe", "unknown-path"]);

        var wrongVerb = entries
            .Where(e => e.Method == "GET" && e.Template.StartsWith("api/", StringComparison.OrdinalIgnoreCase) && !e.Template.Contains('{'))
            .Where(e => !all.Any(o => o.Method == "PUT" && RouteTemplates.Match(o.Template, e.Template) is not null))
            .OrderBy(e => e.Template, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (wrongVerb is not null)
        {
            // No area has PUT on this path (catch-alls included), so nothing is written whichever side answers.
            yield return new ReplayRequest(area, "PUT", "/" + wrongVerb.Template, "/" + RouteTemplates.NewTemplate(area, wrongVerb.Template), new Dictionary<string, string>(), null, false, ["probe", "wrong-verb"]);
        }

        yield return new ReplayRequest(area, "GET", "/", "/", new Dictionary<string, string> { ["Accept"] = "text/html" }, null, false, ["probe", "console"]);
    }

    /// <summary>
    /// Reads by allow-list. A GET, HEAD or OPTIONS is a read unless it is on the deny-list (anything with Ping or a Token
    /// in its name, download-zip, a catch-all route that runs a function or proxy, the git hosting calls that use stored
    /// OAuth tokens, migration status). A POST is a read only if it is in the reviewed read-allowlist.json. PUT, PATCH,
    /// DELETE and everything else mutate. Fixtures can override either way.
    /// </summary>
    public static bool Mutates(string method, string area, string template, ReadAllowlist allowlist, IReadOnlySet<string>? unresolvedGets = null, bool denyUnreviewedGets = false)
    {
        if (method is "GET" or "HEAD" or "OPTIONS")
        {
            // build-corpus --skip-scan: nothing was scanned, so only a GET a person reviewed (safe list or read list) is a read.
            if (denyUnreviewedGets && !(allowlist.IsSafeGet(area, template) || allowlist.Contains(area, method, template)))
            {
                return true;
            }

            // A GET whose action the write scan could not find has not been checked: it counts as mutating unless it is
            // a framework endpoint or a person reviewed it.
            return IsDeniedRead(template) || allowlist.IsDeniedGet(area, template)
                || (unresolvedGets?.Contains($"{area} {template}") == true && !IsFrameworkGet(template) && !allowlist.IsSafeGet(area, template));
        }

        return !(method == "POST" && allowlist.Contains(area, method, template));
    }

    private static readonly string[] FrameworkSegments = ["health", "swagger", "ping"];

    /// <summary>
    /// Endpoints the framework serves (health, swagger, ping) that have no controller action for the write scan to find.
    /// The SignalR hub is not one of them (it is denied, see <see cref="IsDeniedRead"/>) and neither is the GraphQL gateway
    /// (a reviewed-safe entry in read-allowlist.json).
    /// </summary>
    public static bool IsFrameworkGet(string template) =>
        template.Split('/').Any(segment => FrameworkSegments.Contains(segment, StringComparer.OrdinalIgnoreCase));

    private static readonly string[] DeniedSegments =
    [
        "AccessToken", "download-zip", "GetMigrationStatus", "GetPendingDeploy", "GetVersionSource", "IsAuthorized", "GetUser",
        "GetRepos", "GetReposList", "GetBranches", "GithubBranchExists",
    ];

    private static bool IsDeniedRead(string template) =>
        template.Contains("{**", StringComparison.Ordinal)
        || template.Split('/').Any(segment =>
            segment.Contains("Ping", StringComparison.OrdinalIgnoreCase)
            || segment.Contains("Token", StringComparison.OrdinalIgnoreCase)
            // SignalR: a GET there is negotiate or a long-poll. Checked manually per design 11.1, never replayed as a read.
            || segment.Equals("notificationHub", StringComparison.OrdinalIgnoreCase)
            || DeniedSegments.Contains(segment, StringComparer.OrdinalIgnoreCase));
}
