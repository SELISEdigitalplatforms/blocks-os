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
    /// <summary>
    /// Host-level routes the merged Api serves at their old path: <c>/ping</c>, health, Swagger, and logic's
    /// <c>POST /csp-report</c> (Task 20 serves it at the root, <c>Api/Composition/Logic/CspReportEndpoint.cs</c>).
    /// </summary>
    private static readonly string[][] _sharedRoutes =
    [
        ["ping"], ["health", "live"], ["health", "ready"], ["swagger"], ["csp-report"],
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
        ("localization", ["api", "Language", "Gets"]),
        ("localization", ["api", "Module", "Gets"]),
        ("monitor", ["api", "Health", "Ping"]),
        ("*", ["ping"]),
    ];

    /// <summary>The heartbeat ping path (monitor's, and logic's copy): it moves in rollout 3c with the checker, on every host.</summary>
    private static readonly string[] _heartbeatPing = ["api", "Health", "Ping"];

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
        var seen = new HashSet<string>(StringComparer.Ordinal); // nginx path prefixes are case-sensitive
        foreach (var path in ExpandRoot(host, all))
        {
            var prefix = Normalize(path.Path);
            if (prefix.Length == 0 || !seen.Add(prefix))
            {
                continue; // "/" on a console host is the console, not an API alias
            }

            rules.Add(StartsWith(Segments(prefix), _heartbeatPing) && own is not ("monitor" or "logic")
                ? HeartbeatRule(host.Host, own, prefix)
                : RuleFor(host.Host, own, path with { Path = prefix }, all));
        }

        if (host.Mailbox && !rules.Any(r => r.Target == "/logic/SesEvents/Receive"))
        {
            throw new AliasTableException(
                $"Host '{host.Host}' is the mailbox host but its ingress gives no rule that reaches SesEvents/Receive; "
                + "SNS would lose its subscription. List '/SesEvents/Receive' or '/' in the ingress definition.");
        }

        // A blanket /api rule hides the paths that must stay aliased for good; list them so devops sees them.
        if (rules.Any(r => Segments(r.PathPrefix).Count == 1 && Segments(r.PathPrefix)[0].Equals("api", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var (_, permanentPrefix) in _permanent.Where(p => p.Area == own && p.Prefix[0] == "api"))
            {
                var text = "/" + string.Join('/', permanentPrefix);
                if (seen.Add(text))
                {
                    rules.Add(RuleFor(host.Host, own, new IngressPath(text), all));
                }
            }
        }

        // The heartbeat ping path moves in 3c with the checker: under a blanket /api rule it gets its own rule, which is
        // longer, so in 3b it keeps the host's old backend and the blanket rule cannot take it.
        var heartbeatPath = "/" + string.Join('/', _heartbeatPing);
        if (own != "monitor"
            && rules.Any(r => Segments(r.PathPrefix).Count == 1 && Segments(r.PathPrefix)[0].Equals("api", StringComparison.OrdinalIgnoreCase))
            && seen.Add(heartbeatPath))
        {
            rules.Add(own == "logic"
                ? RuleFor(host.Host, own, new IngressPath(heartbeatPath), all)
                : HeartbeatRule(host.Host, own, heartbeatPath));
        }

        // The console's SignalR client connects to /api/NotificationHub (capital N); nginx matches case-sensitively, so
        // the logic console host gets both spellings with WebSocket whether or not the ingress listed them.
        if (own == "logic" && !host.Mailbox)
        {
            foreach (var hub in new[] { "/api/NotificationHub", "/api/notificationHub" })
            {
                if (seen.Add(hub))
                {
                    rules.Add(RuleFor(host.Host, own, new IngressPath(hub, WebSocket: true), all));
                }
            }
        }

        // The step: everything on the monitor host, and the heartbeat ping paths elsewhere, move with the checker (3c).
        return [.. rules.Select(r => own == "monitor" || StartsWith(Segments(r.PathPrefix), _heartbeatPing) ? r with { Step = "3c" } : r)];
    }

    /// <summary>
    /// <c>/api/Health/Ping...</c> on a host whose area does not serve it (data, localization): the host's own area prefix,
    /// as the blanket <c>/api</c> rule would give, which the Api's gateway fallback sends to monitor. No snapshot owner
    /// check: logic and monitor both serve it, and the fallback settles that (logic yields).
    /// </summary>
    private static AliasRule HeartbeatRule(string host, string own, string prefix)
        => new(host, prefix, "/api/" + own + prefix["/api".Length..], WebSocket: false);

    /// <summary>
    /// The host's path rules, with "/" on a mailbox host replaced by the routes of logic's MailBoxSyncService (from the
    /// snapshot's source column), since that host serves nothing else. "/" on a console host stays and is skipped.
    /// </summary>
    private static IEnumerable<IngressPath> ExpandRoot(IngressDefinition host, IReadOnlyList<SnapshotEndpoint> all)
    {
        foreach (var path in host.Paths)
        {
            if (host.Mailbox && Normalize(path.Path).Length == 0)
            {
                var routes = all
                    .Where(e => e.Area == "logic" && e.Source.Contains("MailBoxSyncService", StringComparison.Ordinal))
                    .Select(e => "/" + string.Join('/', Segments(e.Template).TakeWhile(s => !s.StartsWith('{'))))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (routes.Count == 0)
                {
                    throw new AliasTableException(
                        $"Host '{host.Host}' is the mailbox host and its '/' rule expands to the MailBoxSyncService routes, but the snapshot has none "
                        + "(no logic endpoint with source MailBoxSyncService); SesEvents/Receive would not be aliased.");
                }

                foreach (var route in routes)
                {
                    yield return path with { Path = route };
                }
            }
            else
            {
                yield return path;
            }
        }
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
        var backendArea = path.BackendService is null ? null : IngressReader.AreaOfService(path.BackendService);
        if (backendArea is not null && !areas.Contains(backendArea))
        {
            throw new AliasTableException(
                $"Host '{host}': path '{path.Path}' goes to backend '{path.BackendService}' ({backendArea}) in the ingress, but the endpoint snapshot says it belongs to "
                + $"{string.Join(", ", areas)}. The snapshot and the ingress disagree; check which is right before generating.");
        }

        var area = backendArea is not null ? backendArea
            : areas.Contains(own) ? own
            : areas.Contains("os") ? "os"
            : areas.Count == 1 ? areas[0]
            : throw new AliasTableException(
                $"Host '{host}': path '{path.Path}' is served by several other areas ({string.Join(", ", areas)}) and not by the host's own area '{own}' or os; "
                + "say which one in the ingress definition by making the path more specific.");

        var owner = candidates.First(e => e.Area == area);
        var (oldPrefix, newPrefix) = Prefixes(owner); // every owner prefix is covered by the rule or shorter than it (a rule is never shorter than "/api")
        var target = "/" + string.Join('/', [.. newPrefix, .. effective.Skip(oldPrefix.Length)]);
        var webSocket = path.WebSocket || candidates.Where(e => e.Area == area).All(e => IsHub(OldTemplate(e)));
        var permanent = _permanent.Any(p => (p.Area == "*" || p.Area == area) && StartsWith(effective, p.Prefix));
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
