using CompatReplay;
using FluentAssertions;

namespace CompatReplay.Tests;

/// <summary>
/// GETs can write (claim a request, write an audit row, exchange a token). The scan reads the controllers and the services
/// behind every GET of the real snapshot; a GET with a write-like call must be denied or listed as reviewed safe.
/// </summary>
public sealed class GetWriteScanTests
{
    private static readonly ReadAllowlist Allow = ReadAllowlist.Load(Path.Combine(CorpusBuilderTests.RepoRoot(), "tools", "CompatReplay", "read-allowlist.json"));

    private static readonly IReadOnlyList<SnapshotEntry> Snapshot = CorpusBuilder.LoadSnapshot(CorpusBuilderTests.SnapshotDir);

    private static readonly Lazy<IReadOnlyList<ScanResult>> Scan = new(() =>
    {
        var scan = new GetWriteScanner(CorpusBuilderTests.RepoRoot()).Scan(Snapshot);
        if (Environment.GetEnvironmentVariable("COMPAT_SCAN_DUMP") is { Length: > 0 } dump)
        {
            File.WriteAllLines(dump, scan.Select(r => $"{(r.Resolved ? "R" : "U")} {r.Entry.Area} {r.Entry.Template} :: {string.Join(" | ", r.Evidence)}"));
        }

        return scan;
    });

    [Fact]
    public void The_scan_resolves_most_get_actions()
    {
        var unresolved = Scan.Value.Where(r => !r.Resolved).Select(r => $"{r.Entry.Area} {r.Entry.Template}").ToList();

        unresolved.Count.Should().BeLessThan(Scan.Value.Count / 4, "unresolved: " + string.Join("; ", unresolved));
    }

    [Fact]
    public void The_scan_sees_the_two_known_writing_gets()
    {
        string Evidence(string area, string template) =>
            string.Join(" | ", Scan.Value.Single(r => r.Entry.Area == area && r.Entry.Template == template).Evidence);

        Evidence("os", "api/Integration/GetRequest").Should().Contain("TryClaim");
        Evidence("os", "api/Secrets/value").Should().NotBeEmpty();
    }

    [Fact]
    public void Every_get_with_a_write_like_call_is_denied_or_reviewed_safe()
    {
        var offenders = Scan.Value.Where(r => r.Evidence.Count > 0)
            .Where(r => !CorpusBuilder.Mutates("GET", r.Entry.Area, r.Entry.Template, Allow) && !Allow.IsSafeGet(r.Entry.Area, r.Entry.Template))
            .Select(r => $"{r.Entry.Area} {r.Entry.Template}: {string.Join(" | ", r.Evidence.Take(3))}")
            .ToList();

        offenders.Should().BeEmpty("add each to deniedGets, or to getReviewedSafe with a one-line reason after reading the code:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void The_two_known_writing_gets_are_denied()
    {
        CorpusBuilder.Mutates("GET", "os", "api/Integration/GetRequest", Allow).Should().BeTrue();
        CorpusBuilder.Mutates("GET", "os", "api/Secrets/value", Allow).Should().BeTrue();
    }

    [Fact]
    public void Safe_entries_have_a_reason_exist_in_the_snapshot_are_not_denied_and_are_still_flagged()
    {
        var flagged = Scan.Value.Where(r => r.Evidence.Count > 0).Select(r => $"{r.Entry.Area} {r.Entry.Template}").ToHashSet();

        Allow.SafeGets.Should().NotBeEmpty();
        foreach (var safe in Allow.SafeGets)
        {
            safe.Reason.Should().NotBeNullOrWhiteSpace(safe.Template);
            Snapshot.Should().Contain(e => e.Area == safe.Area && e.Method == "GET" && e.Template == safe.Template);
            CorpusBuilder.Mutates("GET", safe.Area, safe.Template, Allow).Should().BeFalse(safe.Template + " is on both lists");
            flagged.Should().Contain($"{safe.Area} {safe.Template}", "a safe entry the scan no longer flags is stale");
        }
    }
}
