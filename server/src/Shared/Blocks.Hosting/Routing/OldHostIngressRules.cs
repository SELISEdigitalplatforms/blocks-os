using Microsoft.AspNetCore.Http;

namespace Blocks.Hosting.Routing;

/// <summary>
/// One path rule of an old host's ingress: on the old <paramref name="Area"/> host, requests whose path starts with
/// <paramref name="PathPrefix"/> (for example <c>/api/Log</c> on the data host) were sent by the ingress to the service
/// that serves them, which may be another one. The Api reads them from the old-ingress reference table
/// (<c>tools/alias-table/examples</c>), the table the alias-table generator reads.
/// </summary>
public sealed record OldHostIngressRule(string Area, string PathPrefix);

/// <summary>
/// The old hosts' ingress path rules under <c>/api/</c>, by area, used by <see cref="LegacyOsRouteResolver"/> for gateway
/// paths: a request to <c>/api/&lt;area&gt;/&lt;rest&gt;</c> that the area does not serve, where the old
/// <c>&lt;area&gt;</c> host's ingress sent <c>/api/&lt;rest&gt;</c> to another service, goes to that service's area.
/// A prefix matches whole segments and compares case-sensitively, as nginx does: <c>/api/Log</c> takes
/// <c>/api/Log</c> and <c>/api/Log/GetLogs</c>, not <c>/api/Logs</c> or <c>/api/log</c>. The rule <c>/api</c> itself
/// (the host's own service) and rules outside <c>/api/</c> are not cross-service rules and are dropped.
/// </summary>
public sealed class OldHostIngressRules
{
    private static readonly PathString _api = new("/api");

    private readonly Dictionary<string, List<string[]>> _byArea = new(StringComparer.Ordinal);

    public OldHostIngressRules(IEnumerable<OldHostIngressRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        foreach (var rule in rules)
        {
            var area = Areas.Normalize(rule.Area);
            if (!new PathString(rule.PathPrefix.TrimEnd('/')).StartsWithSegments(_api, StringComparison.Ordinal, out var rest)
                || Segments(rest) is not { Length: > 0 } segments)
            {
                continue;
            }

            if (!_byArea.TryGetValue(area, out var list))
            {
                _byArea[area] = list = [];
            }

            list.Add(segments);
        }
    }

    /// <summary>No rules.</summary>
    public static OldHostIngressRules None { get; } = new([]);

    /// <summary>Every rule kept, as <c>area /api/prefix</c>, for diagnostics and tests.</summary>
    public IReadOnlyList<OldHostIngressRule> Rules =>
        [.. _byArea.SelectMany(pair => pair.Value.Select(segments => new OldHostIngressRule(pair.Key, "/api/" + string.Join('/', segments))))];

    /// <summary>
    /// True when the old <paramref name="area"/> host's ingress had a path rule under <c>/api/</c> that
    /// <c>/api</c> + <paramref name="rest"/> falls under.
    /// </summary>
    public bool Covers(string area, PathString rest)
    {
        if (!_byArea.TryGetValue(area, out var prefixes))
        {
            return false;
        }

        var path = Segments(rest);
        return prefixes.Exists(prefix => prefix.Length <= path.Length
            && prefix.AsSpan().SequenceEqual(path.AsSpan(0, prefix.Length)));
    }

    private static string[] Segments(PathString path) =>
        (path.Value ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
}
