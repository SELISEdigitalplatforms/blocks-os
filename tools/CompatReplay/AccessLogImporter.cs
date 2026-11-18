using System.Text.Json;
using System.Text.RegularExpressions;

namespace CompatReplay;

public sealed record LogSource(string Client, TextReader Reader);

public sealed record ImportResult(IReadOnlyList<UsageEntry> Usage, IReadOnlyList<UnmatchedEntry> Unmatched);

/// <summary>
/// Counts what each client calls from gateway and ingress access logs, keeping only (client, method, path). Input, one
/// request per line, any mix of these (blank lines and lines starting with <c>#</c> are skipped):
/// <list type="number">
/// <item>nginx / ingress-nginx "combined" lines: the quoted request line <c>"GET /path?query HTTP/1.1"</c> is read, nothing else on the line is kept.</item>
/// <item>Plain lines <c>METHOD /path</c>, optionally with a leading count as <c>sort | uniq -c</c> writes it: <c>12 GET /api/Key/Gets</c>.</item>
/// <item>JSON lines with <c>method</c> (or <c>request_method</c>, <c>verb</c>) and one of <c>path</c>, <c>uri</c>, <c>request_uri</c>, <c>url</c>, <c>request</c>; other fields are ignored.</item>
/// </list>
/// Query strings, headers, bodies, client addresses and tokens are never read into the result. A path is matched to a
/// snapshot endpoint: <c>/&lt;area&gt;/v4/&lt;route&gt;</c> (gateway; assumed to forward to <c>api/&lt;route&gt;</c> of that area),
/// <c>/api/&lt;area&gt;/&lt;route&gt;</c> (new), or a legacy <c>/api/&lt;route&gt;</c>, resolved like the Api does: os first, else the single other
/// area that serves it, else unmatched. Unmatched paths are listed with everything after the first two segments masked as {x}.
/// </summary>
public static partial class AccessLogImporter
{
    private static readonly string[] MethodFields = ["method", "request_method", "verb"];
    private static readonly string[] PathFields = ["path", "uri", "request_uri", "url", "request"];

    [GeneratedRegex("\"(GET|HEAD|POST|PUT|PATCH|DELETE|OPTIONS) (\\S+) HTTP/[\\d.]+\"")]
    private static partial Regex Combined();

    [GeneratedRegex(@"^(?:(\d+)\s+)?(GET|HEAD|POST|PUT|PATCH|DELETE|OPTIONS)\s+(\S+)\s*$")]
    private static partial Regex Plain();

    public static ImportResult Import(IEnumerable<LogSource> sources, IReadOnlyList<SnapshotEntry> snapshot, int top)
    {
        var usage = new List<UsageEntry>();
        var unmatched = new List<UnmatchedEntry>();
        foreach (var source in sources)
        {
            var counts = new Dictionary<(string Area, string Method, string Template), int>();
            var misses = new Dictionary<(string Method, string Path), int>();
            string? line;
            while ((line = source.Reader.ReadLine()) is not null)
            {
                if (!TryParse(line, out var count, out var method, out var path))
                {
                    continue;
                }

                var hit = Resolve(method, path, snapshot);
                if (hit is { } found)
                {
                    counts[found] = counts.GetValueOrDefault(found) + count;
                }
                else
                {
                    var masked = (method, Mask(path));
                    misses[masked] = misses.GetValueOrDefault(masked) + count;
                }
            }

            usage.AddRange(counts.OrderByDescending(c => c.Value).ThenBy(c => c.Key.Template, StringComparer.Ordinal).Take(top)
                .Select(c => new UsageEntry(source.Client, c.Key.Area, c.Key.Method, c.Key.Template, c.Value)));
            unmatched.AddRange(misses.OrderByDescending(c => c.Value).ThenBy(c => c.Key.Path, StringComparer.Ordinal).Take(top)
                .Select(c => new UnmatchedEntry(source.Client, c.Key.Method, c.Key.Path, c.Value)));
        }

        return new ImportResult(usage, unmatched);
    }

    private static bool TryParse(string line, out int count, out string method, out string path)
    {
        count = 1;
        method = path = string.Empty;
        var text = line.Trim();
        if (text.Length == 0 || text[0] == '#')
        {
            return false;
        }

        string? target = null;
        if (text[0] == '{')
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                var m = MethodFields.Select(f => Property(root, f)).FirstOrDefault(v => v is not null);
                var p = PathFields.Select(f => Property(root, f)).FirstOrDefault(v => v is not null);
                if (m is null || p is null)
                {
                    return false;
                }

                method = m.ToUpperInvariant();
                target = p;
                // A "request" field may hold a whole request line: "GET /x HTTP/1.1".
                var inner = p.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (inner.Length >= 2)
                {
                    target = inner[1];
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }
        else if (Combined().Match(text) is { Success: true } combined)
        {
            method = combined.Groups[1].Value;
            target = combined.Groups[2].Value;
        }
        else if (Plain().Match(text) is { Success: true } plain)
        {
            count = plain.Groups[1].Success ? int.Parse(plain.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 1;
            method = plain.Groups[2].Value;
            target = plain.Groups[3].Value;
        }

        if (target is null)
        {
            return false;
        }

        path = NormalisePath(target);
        return path.Length > 0;
    }

    private static string? Property(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string NormalisePath(string target)
    {
        var path = target;
        if (Uri.TryCreate(target, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
        {
            path = absolute.AbsolutePath;
        }

        var cut = path.IndexOfAny(['?', '#']);
        if (cut >= 0)
        {
            path = path[..cut];
        }

        if (!path.StartsWith('/'))
        {
            return string.Empty;
        }

        return path.Length > 1 ? path.TrimEnd('/') : path;
    }

    private static (string Area, string Method, string Template)? Resolve(string method, string path, IReadOnlyList<SnapshotEntry> snapshot)
    {
        var segments = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? hint = null;
        var route = string.Join('/', segments);
        if (segments.Length >= 2 && IsArea(segments[0]) && segments[1].Equals("v4", StringComparison.OrdinalIgnoreCase))
        {
            hint = segments[0].ToLowerInvariant();
            route = "api/" + string.Join('/', segments.Skip(2));
        }
        else if (segments.Length >= 3 && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase) && IsArea(segments[1]))
        {
            hint = segments[1].ToLowerInvariant();
            route = "api/" + string.Join('/', segments.Skip(2));
        }

        var candidates = Candidates(method, route, hint, snapshot);
        if (candidates.Count == 0 && hint is not null)
        {
            // /api/Monitor/... may be a controller called Monitor on a legacy path, not the monitor area.
            hint = null;
            route = string.Join('/', segments);
            candidates = Candidates(method, route, hint, snapshot);
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        var best = candidates.GroupBy(c => c.Entry.Area).Select(g => g.MaxBy(c => c.Score)).ToList();
        var chosen = hint is not null || best.Count == 1
            ? best.MaxBy(c => c.Score)
            : best.FirstOrDefault(c => c.Entry.Area == "os");
        return chosen.Entry is null ? null : (chosen.Entry.Area, chosen.Entry.Method, chosen.Entry.Template);
    }

    private static List<(SnapshotEntry Entry, int Score)> Candidates(string method, string route, string? hint, IReadOnlyList<SnapshotEntry> snapshot) =>
        snapshot
            .Where(e => e.Method.Equals(method, StringComparison.OrdinalIgnoreCase) && (hint is null || e.Area == hint))
            .Select(e => (Entry: e, Score: RouteTemplates.Match(e.Template, route)))
            .Where(c => c.Score is not null)
            .Select(c => (c.Entry, Score: c.Score!.Value))
            .ToList();

    private static bool IsArea(string segment) => RouteTemplates.Areas.Contains(segment, StringComparer.OrdinalIgnoreCase);

    /// <summary>Keeps the first two segments and replaces the rest with {x}: ids, tokens and slugs live after them.</summary>
    private static string Mask(string path)
    {
        var segments = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var kept = segments.Length <= 2 ? segments : segments.Take(2).Append("{x}").ToArray();
        return "/" + string.Join('/', kept);
    }
}
