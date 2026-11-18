using Blocks.Hosting.Routing;
using Microsoft.Extensions.Configuration;

namespace SecretsMerge;

public enum KeyStatus
{
    /// <summary>In one document only: taken as is.</summary>
    Single,
    /// <summary>Equal in every document that has it: taken once.</summary>
    Same,
    /// <summary>Differing; a resolution took one area's value.</summary>
    TakenFrom,
    /// <summary>Differing; kept per area under <c>Areas:&lt;Area&gt;:&lt;key&gt;</c>.</summary>
    PerArea,
    /// <summary>Left out; a person adds the agreed value.</summary>
    Manual,
    /// <summary>Differing with no usable resolution.</summary>
    Unresolved,
    /// <summary><c>Salt</c> or <c>RootTenantId</c> differs between documents; no resolution is accepted.</summary>
    MustMatch,
}

public sealed record KeyReport(string Key, KeyStatus Status, IReadOnlyList<string> Areas);

public sealed record MergeResult(IReadOnlyDictionary<string, string?> Document, IReadOnlyList<KeyReport> Report, bool Ok);

/// <summary>Merges the five services' flattened documents (design §7.5).</summary>
public static class SecretsMerger
{
    private static readonly string[] _mustMatch = ["Salt", "RootTenantId"];
    private static readonly string[] _areaOrder = ["os", "data", "logic", "localization", "monitor"];

    public static MergeResult Merge(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> byArea,
        Resolutions resolutions)
    {
        ArgumentNullException.ThrowIfNull(byArea);
        ArgumentNullException.ThrowIfNull(resolutions);

        var areas = byArea
            .Select(a => (Area: Areas.Normalize(a.Key), Values: a.Value))
            .OrderBy(a => Array.IndexOf(_areaOrder, a.Area))
            .ToList();

        var keys = areas.SelectMany(a => a.Values.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var document = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var report = new List<KeyReport>();

        foreach (var key in keys)
        {
            var holders = areas
                .Select(a => (a.Area, Found: TryGet(a.Values, key, out var value), Value: value))
                .Where(h => h.Found)
                .Select(h => (h.Area, h.Value))
                .ToList();
            var holderAreas = holders.Select(h => h.Area).ToList();
            var equal = holders.Select(h => h.Value).Distinct(StringComparer.Ordinal).Count() == 1;

            if (IsMustMatch(key) && !equal)
            {
                report.Add(new KeyReport(key, KeyStatus.MustMatch, holderAreas));
                continue;
            }

            var resolution = resolutions.Find(key);
            if (resolution?.Kind == ResolutionKind.Manual)
            {
                report.Add(new KeyReport(key, KeyStatus.Manual, holderAreas));
            }
            else if (holders.Count == 1)
            {
                document[key] = holders[0].Value;
                report.Add(new KeyReport(key, KeyStatus.Single, holderAreas));
            }
            else if (equal)
            {
                document[key] = holders[0].Value;
                report.Add(new KeyReport(key, KeyStatus.Same, holderAreas));
            }
            else if (resolution?.Kind == ResolutionKind.Area && holderAreas.Contains(resolution.Area!))
            {
                document[key] = holders.First(h => h.Area == resolution.Area).Value;
                report.Add(new KeyReport(key, KeyStatus.TakenFrom, holderAreas));
            }
            else if (resolution?.Kind == ResolutionKind.PerArea && resolutions.AllowsPerArea(key, holderAreas))
            {
                foreach (var (area, value) in holders)
                {
                    document[ConfigurationPath.Combine("Areas", Areas.SectionName(area), key)] = value;
                }

                report.Add(new KeyReport(key, KeyStatus.PerArea, holderAreas));
            }
            else
            {
                report.Add(new KeyReport(key, KeyStatus.Unresolved, holderAreas));
            }
        }

        report = MarkShapeConflicts(document, report);

        var ok = report.All(r => r.Status is not (KeyStatus.Unresolved or KeyStatus.MustMatch));
        return new MergeResult(ok ? document : new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase), report, ok);
    }

    private static bool TryGet(IReadOnlyDictionary<string, string?> values, string key, out string? value)
    {
        foreach (var (k, v) in values)
        {
            if (k.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                value = v;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool IsMustMatch(string key) =>
        _mustMatch.Any(m => key.Equals(m, StringComparison.OrdinalIgnoreCase)
            || key.StartsWith(m + ConfigurationPath.KeyDelimiter, StringComparison.OrdinalIgnoreCase));

    /// <summary>A key that holds a value in one document and sub-keys in another cannot be one document: Unresolved.</summary>
    private static List<KeyReport> MarkShapeConflicts(Dictionary<string, string?> document, List<KeyReport> report)
    {
        var conflicts = document.Keys
            .Where(k => document.Keys.Any(o => o.StartsWith(k + ConfigurationPath.KeyDelimiter, StringComparison.OrdinalIgnoreCase)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (conflicts.Count == 0)
        {
            return report;
        }

        return report
            .Select(r => conflicts.Contains(r.Key) ? r with { Status = KeyStatus.Unresolved } : r)
            .ToList();
    }
}
