namespace CompatReplay;

/// <summary>What the write scan found that blocks a corpus, and the GETs the scan could not resolve.</summary>
internal sealed record GateResult(IReadOnlyList<string> Refusals, IReadOnlySet<string> Unresolved);

/// <summary>
/// Deny by default for <c>build-corpus</c>. A GET the scan flags, or cannot resolve, and that is not framework, must be on
/// the deny list (deniedGets or the name rules) or the reviewed-safe list; otherwise no corpus is written. A GET that reaches
/// a unique index or the Uilm <c>MarkLiveAsync</c> must be denied, review is not enough. Unresolved GETs are handed to the
/// builder as mutating.
/// </summary>
internal static class GetScanGate
{
    public static GateResult Check(IReadOnlyList<SnapshotEntry> snapshot, IReadOnlyList<ScanResult> scan, ReadAllowlist allow)
    {
        var refusals = new SortedSet<string>(StringComparer.Ordinal);
        var unresolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scanned = scan.Select(r => $"{r.Entry.Area} {r.Entry.Template}").ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var r in scan)
        {
            var key = $"{r.Entry.Area} {r.Entry.Template}";
            if (!r.Resolved)
            {
                unresolved.Add(key);
            }

            if (CorpusBuilder.Mutates("GET", r.Entry.Area, r.Entry.Template, allow))
            {
                continue;
            }

            var safe = allow.IsSafeGet(r.Entry.Area, r.Entry.Template);
            if (!r.Resolved)
            {
                if (!CorpusBuilder.IsFrameworkGet(r.Entry.Template) && !safe)
                {
                    refusals.Add($"{key}: unresolved, the scan could not find the action ({r.Entry.Source})");
                }

                continue;
            }

            var mustDeny = r.DeepHits.Where(h => h.EndsWith(GetWriteScanner.UniqueMarker, StringComparison.Ordinal)
                || (h.StartsWith("MarkLiveAsync@", StringComparison.Ordinal) && h.Contains("UilmStoredFileRepository.cs", StringComparison.Ordinal))).ToList();
            if (mustDeny.Count > 0)
            {
                refusals.Add($"{key}: reaches {string.Join(", ", mustDeny)}; deny it (deniedGets)");
            }
            else if ((r.Evidence.Count > 0 || r.DeepHits.Count > 0) && !safe)
            {
                refusals.Add($"{key}: flagged, deny it or review it (getReviewedSafe): {string.Join(" | ", r.Evidence.Concat(r.DeepHits).Take(3))}");
            }
        }

        // The scan only looks at api/ GETs. Any other GET that is not framework has not been looked at.
        foreach (var e in snapshot.Where(e => e.Method == "GET" && !scanned.Contains($"{e.Area} {e.Template}")))
        {
            var key = $"{e.Area} {e.Template}";
            unresolved.Add(key);
            if (!CorpusBuilder.IsFrameworkGet(e.Template) && !CorpusBuilder.Mutates("GET", e.Area, e.Template, allow) && !allow.IsSafeGet(e.Area, e.Template))
            {
                refusals.Add($"{key}: unresolved, not an api/ route so the scan did not look at it ({e.Source})");
            }
        }

        return new GateResult(refusals.ToList(), unresolved);
    }
}
