using AliasTable;

namespace CompatReplay;

/// <summary>One path rule of an old host's ingress (<c>/api/Log</c> on the data host), as the alias-table tool reads it.</summary>
public sealed record OldHostRule(string Area, string PathPrefix);

/// <summary>
/// The old-ingress reference table (<c>tools/alias-table/examples</c>, or real ingress files), read with the alias-table
/// tool's own reader. The Api reads the same files for its gateway cross-service rule (<c>OldHostIngressTable</c>).
/// </summary>
public static class OldHostRules
{
    public static IReadOnlyList<OldHostRule> Load(string directory) =>
        [.. IngressReader.ReadDirectory(directory).SelectMany(d => d.Paths.Select(p => new OldHostRule(d.Area, p.Path)))];

    /// <summary>
    /// True when the old <paramref name="area"/> host had a rule under <c>/api/</c> that <paramref name="route"/>
    /// (<c>api/...</c>) falls under: whole segments, compared case-sensitively as nginx does. The host's own
    /// <c>/api</c> rule is not a cross-service rule.
    /// </summary>
    public static bool Covers(IEnumerable<OldHostRule> rules, string area, string route)
    {
        var path = route.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return rules.Where(r => r.Area.Equals(area, StringComparison.OrdinalIgnoreCase)).Any(rule =>
        {
            var prefix = rule.PathPrefix.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return prefix.Length > 1 && prefix[0] == "api" && prefix.Length <= path.Length
                && prefix.AsSpan().SequenceEqual(path.AsSpan(0, prefix.Length));
        });
    }
}
