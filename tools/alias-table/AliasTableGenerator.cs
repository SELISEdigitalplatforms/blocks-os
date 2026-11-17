namespace AliasTable;

public sealed class AliasTableException(string message) : Exception(message)
{
}

/// <summary>
/// Builds one old host's alias table (design §7.2): for every path rule of the host's ingress, the path on the merged
/// Api that serves it. The owner of a path is found in the endpoint snapshot: the host's own area first, then os, then
/// the one other area that has it; a path nobody owns, or that two other areas own, fails generation.
/// </summary>
public static class AliasTableGenerator
{
    /// <summary>Where each snapshot template lives on the merged Api: an old prefix is replaced by a new one.</summary>
    private static readonly string[][] _sharedRoutes =
    [
        ["ping"], ["health", "live"], ["health", "ready"], ["swagger"],
    ];

    /// <summary>Paths outside systems store, so their aliases stay after the old services are shut down (§10.2 step 7).</summary>
    private static readonly (string Area, string[] Prefix)[] _permanent =
    [
        ("logic", ["api", "Workflow", "Webhook"]),
        ("data", ["api", "objects", "download-zip"]),
        ("localization", ["api", "Key", "GetUilmFile"]),
        ("localization", ["api", "Key", "GetCloudUilmFile"]),
        ("localization", ["api", "Key", "GetUilmManifest"]),
        ("logic", ["SesEvents", "Receive"]),
        ("*", ["ping"]),
    ];

    /// <summary>Old paths outside <c>/api</c> that are not snapshot templates themselves: SignalR's hub path in the data console.</summary>
    private static readonly (string[] From, string[] To)[] _legacyPaths =
    [
        (["NotificationHub"], ["api", "notificationHub"]),
    ];

    public static IReadOnlyList<AliasRule> Generate(IngressDefinition host, IReadOnlyList<SnapshotEndpoint> all)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(all);

        var own = host.Area.ToLowerInvariant();
        if (!SnapshotReader.Areas.Contains(own))
        {
            throw new AliasTableException($"Host '{host.Host}': area '{host.Area}' is not one of {string.Join(", ", SnapshotReader.Areas)}.");
        }

        if (own == "os")
        {
            return []; // the Api routes legacy os paths itself (LegacyOsRouteRewriteMiddleware): no aliases
        }

        var rules = new List<AliasRule>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in host.Paths)
        {
            var prefix = Normalize(path.Path);
            if (prefix.Length == 0 || !seen.Add(prefix))
            {
                continue; // "/" is the console, not an API alias
            }

            rules.Add(RuleFor(host.Host, own, path with { Path = prefix }, all));
        }

        // A blanket /api rule hides the paths that must stay aliased for good; list them so devops sees them.
        if (rules.Any(r => Segments(r.PathPrefix).Count == 1 && Segments(r.PathPrefix)[0].Equals("api", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var (area, permanentPrefix) in _permanent.Where(p => p.Area == own && p.Prefix[0] == "api"))
            {
                var text = "/" + string.Join('/', permanentPrefix);
                if (seen.Add(text))
                {
                    rules.Add(RuleFor(host.Host, own, new IngressPath(text), all));
                }
            }
        }

        return rules;
    }

    /// <summary>True when <paramref name="target"/> (a path on the merged Api, possibly a prefix) is served by some snapshot endpoint.</summary>
    public static bool TargetIsServed(string target, IReadOnlyList<SnapshotEndpoint> all)
    {
        var wanted = Segments(target);
        return all.Any(e => Matches(wanted, NewTemplate(e)));
    }

    private static AliasRule RuleFor(string host, string own, IngressPath path, IReadOnlyList<SnapshotEndpoint> all)
    {
        var requested = Segments(path.Path);
        var effective = requested;
        foreach (var (from, to) in _legacyPaths)
        {
            if (StartsWith(requested, from))
            {
                effective = [.. to, .. requested.Skip(from.Length)];
                break;
            }
        }

        var candidates = all.Where(e => Matches(effective, OldTemplate(e))).ToList();
        if (candidates.Count == 0)
        {
            throw new AliasTableException(
                $"Host '{host}': path '{path.Path}' has no owner in the endpoint snapshot. "
                + "Add the route to the snapshot, or remove the path from the ingress definition.");
        }

        var areas = candidates.Select(e => e.Area).Distinct().ToList();
        var area = areas.Contains(own) ? own
            : areas.Contains("os") ? "os"
            : areas.Count == 1 ? areas[0]
            : throw new AliasTableException(
                $"Host '{host}': path '{path.Path}' is served by several other areas ({string.Join(", ", areas)}) and not by the host's own area '{own}' or os; "
                + "say which one in the ingress definition by making the path more specific.");

        var owner = candidates.First(e => e.Area == area);
        var (oldPrefix, newPrefix) = Prefixes(owner); // every owner prefix is covered by the rule or shorter than it (a rule is never shorter than "/api")
        var target = "/" + string.Join('/', [.. newPrefix, .. effective.Skip(oldPrefix.Length)]);
        var webSocket = path.WebSocket || candidates.Where(e => e.Area == area).All(e => IsHub(OldTemplate(e)));
        var permanent = _permanent.Any(p => StartsWith(effective, p.Prefix));
        return new AliasRule(host, path.Path, target, webSocket, permanent);
    }

    private static bool IsHub(string[] template)
        => template.Length >= 2 && template[0] == "api" && template[1].Equals("notificationHub", StringComparison.OrdinalIgnoreCase);

    /// <summary>The old prefix of an endpoint's template that the merged Api replaces, and what replaces it.</summary>
    private static (string[] Old, string[] New) Prefixes(SnapshotEndpoint e)
    {
        var old = OldTemplate(e);
        if (old.Length > 0 && old[0] == "api")
        {
            return (["api"], ["api", e.Area]);
        }

        if (_sharedRoutes.Any(s => StartsWith(old, s)))
        {
            return ([], []);
        }

        if (old.Length >= 2 && old[0] == "SesEvents" && old[1] == "Receive")
        {
            return ([], ["logic"]);
        }

        return ([], ["api", e.Area]);
    }

    private static string[] OldTemplate(SnapshotEndpoint e) => Segments(e.Template).ToArray();

    private static string[] NewTemplate(SnapshotEndpoint e)
    {
        var (old, replacement) = Prefixes(e);
        return [.. replacement, .. OldTemplate(e).Skip(old.Length)];
    }

    /// <summary>
    /// Whether two paths overlap: the shorter is a prefix of the longer, segment by segment. Literals compare without
    /// case; a <c>{parameter}</c> matches any segment and <c>{**catchAll}</c> the rest.
    /// </summary>
    private static bool Matches(IReadOnlyList<string> path, IReadOnlyList<string> template)
    {
        for (var i = 0; i < Math.Min(path.Count, template.Count); i++)
        {
            if (template[i].StartsWith("{*", StringComparison.Ordinal))
            {
                return true;
            }

            if (template[i].StartsWith('{') || path[i].StartsWith('{'))
            {
                continue;
            }

            if (!path[i].Equals(template[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static bool StartsWith(IReadOnlyList<string> path, IReadOnlyList<string> prefix)
    {
        if (path.Count < prefix.Count)
        {
            return false;
        }

        for (var i = 0; i < prefix.Count; i++)
        {
            if (!path[i].Equals(prefix[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static List<string> Segments(string path)
        => path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>Leading slash, no trailing slash or <c>/*</c>; empty for the root.</summary>
    internal static string Normalize(string path)
    {
        var trimmed = path.Trim();
        if (trimmed.EndsWith('*'))
        {
            trimmed = trimmed[..^1];
        }

        var segments = Segments(trimmed);
        return segments.Count == 0 ? string.Empty : "/" + string.Join('/', segments);
    }
}
