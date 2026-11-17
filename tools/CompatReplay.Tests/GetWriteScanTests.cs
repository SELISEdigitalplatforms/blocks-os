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

        if (Environment.GetEnvironmentVariable("COMPAT_SCAN_DUMP") is { Length: > 0 } deep)
        {
            File.WriteAllLines(deep + ".deep", scan.Where(r => r.DeepHits.Count > 0).Select(r => $"{r.Entry.Area} {r.Entry.Template} :: {string.Join(" | ", r.DeepHits)}"));
        }

        return scan;
    });

    [Fact]
    public void Every_unresolved_get_is_on_a_list_or_is_a_framework_endpoint()
    {
        var offenders = Scan.Value.Where(r => !r.Resolved)
            .Where(r => !CorpusBuilder.IsFrameworkGet(r.Entry.Template) && !CorpusBuilder.Mutates("GET", r.Entry.Area, r.Entry.Template, Allow) && !Allow.IsSafeGet(r.Entry.Area, r.Entry.Template))
            .Select(r => $"{r.Entry.Area} {r.Entry.Template} ({r.Entry.Source})")
            .ToList();

        offenders.Should().BeEmpty("the scan could not find the action; deny it, review it, or fix the scanner:\n" + string.Join("\n", offenders));
        Scan.Value.Count(r => !r.Resolved).Should().BeLessThan(Scan.Value.Count / 10);
    }

    /// <summary>
    /// The replay is answered by the merged code, so every area's GETs are scanned in <c>server/src</c> (the Api's
    /// <c>Controllers/&lt;Area&gt;</c> and the domain services behind them), never in an old copy under <c>import/</c>.
    /// </summary>
    [Theory]
    [InlineData("os")]
    [InlineData("data")]
    [InlineData("logic")]
    [InlineData("localization")]
    [InlineData("monitor")]
    public void Every_area_is_scanned_in_server_src(string area)
    {
        var resolved = Scan.Value.Where(r => r.Entry.Area == area && r.Resolved).ToList();
        resolved.Should().NotBeEmpty();
        resolved.Where(r => !(r.File ?? string.Empty).Replace('\\', '/').Contains("/server/src/", StringComparison.Ordinal))
            .Select(r => $"{r.Entry.Template}: {r.File}")
            .Should().BeEmpty("{0}'s GETs are scanned in the merged code", area);
    }

    /// <summary>
    /// The gate per area, on the merged code: every GET the scan flags (a write-like call, or a reached EnsureIndexes*
    /// or MarkLiveAsync) is denied or reviewed safe. Nothing flagged is left on no list.
    /// </summary>
    [Theory]
    [InlineData("os")]
    [InlineData("data")]
    [InlineData("logic")]
    [InlineData("localization")]
    [InlineData("monitor")]
    public void Every_flagged_get_of_the_area_is_on_a_list(string area)
    {
        var offenders = Scan.Value.Where(r => r.Entry.Area == area && (r.Evidence.Count > 0 || r.DeepHits.Count > 0))
            .Where(r => !CorpusBuilder.Mutates("GET", r.Entry.Area, r.Entry.Template, Allow) && !Allow.IsSafeGet(r.Entry.Area, r.Entry.Template))
            .Select(r => $"{r.Entry.Template}: {string.Join(" | ", r.Evidence.Concat(r.DeepHits).Take(4))}")
            .ToList();

        offenders.Should().BeEmpty("deny it (deniedGets) or review it (getReviewedSafe):\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void The_scan_finds_actions_routed_with_an_absolute_route_or_a_root_get()
    {
        bool Resolved(string area, string template) => Scan.Value.Single(r => r.Entry.Area == area && r.Entry.Template == template).Resolved;

        Resolved("logic", "api/fn/runs/{runId}").Should().BeTrue("[HttpGet(\"~/api/...\")]");
        Resolved("monitor", "api/Monitor/reports").Should().BeTrue();
        Resolved("logic", "api/Notifier/push-status").Should().BeTrue("root [HttpGet] named GetPushStatus");
        Resolved("os", "api/Version").Should().BeTrue("root [HttpGet] named Get");
        Resolved("data", "api/schemas").Should().BeTrue();
    }

    [Theory]
    [InlineData("monitor", "api/Monitor/repos-list")]
    [InlineData("monitor", "api/Monitor/repo-details")]
    [InlineData("monitor", "api/Monitor/reports")]
    [InlineData("logic", "api/Notifier/push-web-config")]
    [InlineData("localization", "api/Key/GetTimeline")]
    [InlineData("localization", "api/Key/GetTimelineByOperationId")]
    [InlineData("localization", "api/Key/GetUilmExportedFiles")]
    [InlineData("localization", "api/Key/GetDuplicateSummary")]
    [InlineData("localization", "api/Key/GetLocalizationTimeline")]
    public void These_gets_write_or_call_out_and_are_denied(string area, string template)
    {
        Snapshot.Should().Contain(e => e.Area == area && e.Method == "GET" && e.Template == template);
        CorpusBuilder.Mutates("GET", area, template, Allow).Should().BeTrue();
    }

    [Fact]
    public void Notes_say_what_the_get_really_does()
    {
        Allow.DeniedGets.Single(d => d.Area == "logic" && d.Template == "api/Proxies/{proxyId}/export").Reason.Should().Contain("conservative: name collision in scan");
        foreach (var d in Allow.DeniedGets.Where(d => d.Template.StartsWith("api/Key/", StringComparison.Ordinal) && d.Area == "localization"))
        {
            d.Reason.Should().Contain("creates a unique index on first use (schema change on shared data)");
        }

        Allow.SafeGets.Where(s => s.Reason.Contains("audit only", StringComparison.OrdinalIgnoreCase)).Should().OnlyContain(s => s.Reason.Contains("writes an append-only audit row"));
        Allow.SafeGets.Should().NotContain(s => s.Reason.Contains("creates a unique index"), "unique-index GETs are denied");
    }

    [Fact]
    public void Service_get_all_posts_are_not_reads_because_they_write_a_secret_read_audit_row()
    {
        foreach (var area in new[] { "os", "logic" })
        {
            Allow.Contains(area, "POST", "api/Service/GetAll").Should().BeFalse(area);
            CorpusBuilder.Mutates("POST", area, "api/Service/GetAll", Allow).Should().BeTrue(area);
            Allow.Excluded.Should().Contain(x => x.Area == area && x.Template == "api/Service/GetAll" && x.Reason.Contains("secret-read audit"));
        }
    }

    [Fact]
    public void The_docs_say_first_pass_reads_may_write_and_a_scan_cannot_prove_otherwise()
    {
        foreach (var file in new[] { Path.Combine("tools", "CompatReplay", "README.md"), Path.Combine("docs", "compatibility.md") })
        {
            var text = File.ReadAllText(Path.Combine(CorpusBuilderTests.RepoRoot(), file));
            text.Should().Contain("audit rows", file).And.Contain("lazily create indexes", file)
                .And.Contain("text scan cannot prove", file).And.Contain("compat tenant", file);
        }
    }

    [Fact]
    public void The_docs_describe_source_root_skip_scan_the_receiver_rule_and_the_two_framework_changes()
    {
        foreach (var file in new[] { Path.Combine("tools", "CompatReplay", "README.md"), Path.Combine("docs", "compatibility.md") })
        {
            var text = File.ReadAllText(Path.Combine(CorpusBuilderTests.RepoRoot(), file));
            text.Should().Contain("--source-root", file).And.Contain("--skip-scan", file)
                .And.Contain("repo|store|collection|db|database|context|cache|ledger|publisher", file)
                .And.Contain("notificationHub", file).And.Contain("api/gateway", file);
        }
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

    private const string LazyIndexReason = "creates indexes lazily on first use (schema change on shared data)";

    [Fact]
    public void Every_get_that_reaches_EnsureIndexes_is_denied_or_reviewed_safe_with_the_lazy_index_reason_and_unique_index_ones_are_denied()
    {
        var reaching = Scan.Value.Where(r => r.DeepHits.Any(h => h.StartsWith("EnsureIndexes", StringComparison.Ordinal))).ToList();
        reaching.Should().NotBeEmpty("the logic and os repositories create indexes lazily");

        var offenders = new List<string>();
        foreach (var r in reaching)
        {
            var unique = r.DeepHits.Any(h => h.EndsWith(GetWriteScanner.UniqueMarker, StringComparison.Ordinal));
            var denied = CorpusBuilder.Mutates("GET", r.Entry.Area, r.Entry.Template, Allow);
            var reason = Allow.SafeGets.FirstOrDefault(x => x.Area == r.Entry.Area && x.Template == r.Entry.Template)?.Reason ?? string.Empty;
            if (unique && !denied)
            {
                offenders.Add($"{r.Entry.Area} {r.Entry.Template}: reaches a unique index, deny it ({string.Join(", ", r.DeepHits.Where(h => h.EndsWith(GetWriteScanner.UniqueMarker, StringComparison.Ordinal)))})");
            }
            else if (!unique && !denied && !reason.Contains(LazyIndexReason, StringComparison.Ordinal))
            {
                offenders.Add($"{r.Entry.Area} {r.Entry.Template}: deny it, or review it with the reason \"{LazyIndexReason}\"");
            }
        }

        offenders.Should().BeEmpty(string.Join("\n", offenders));
    }

    [Fact]
    public void Unique_index_repositories_are_found_by_the_scan()
    {
        var hits = Scan.Value.SelectMany(r => r.DeepHits).Where(h => h.EndsWith(GetWriteScanner.UniqueMarker, StringComparison.Ordinal)).ToList();
        hits.Should().Contain(h => h.Contains("ProxyRepository.cs", StringComparison.Ordinal));
        hits.Should().Contain(h => h.Contains("ProxyVersionRepository.cs", StringComparison.Ordinal));
        hits.Should().Contain(h => h.Contains("FunctionVersionRepository.cs", StringComparison.Ordinal));
        Scan.Value.Single(r => r.Entry.Area == "logic" && r.Entry.Template == "api/Functions/GetVersions").DeepHits
            .Should().Contain(h => h.Contains("FunctionVersionRepository.cs#unique", StringComparison.Ordinal));
        CorpusBuilder.Mutates("GET", "logic", "api/Functions/GetVersions", Allow).Should().BeTrue();
        CorpusBuilder.Mutates("GET", "logic", "api/Proxies/{proxyId}", Allow).Should().BeTrue();
    }

    [Fact]
    public void The_uilm_MarkLiveAsync_writes_a_store_so_a_get_reaching_it_is_denied_and_the_data_MarkLiveAsync_is_reviewed_safe()
    {
        var uilm = File.ReadAllText(Path.Combine(CorpusBuilderTests.RepoRoot(), "server", "src", "DomainServices", "Localization.DomainService", "Repositories", "UilmStorage", "UilmStoredFileRepository.cs"));
        uilm[uilm.IndexOf("public async Task MarkLiveAsync", StringComparison.Ordinal)..].Split("public async Task RetireAsync")[0].Should().Contain("UpdateManyAsync");

        foreach (var r in Scan.Value.Where(r => r.DeepHits.Any(h => h.StartsWith("MarkLiveAsync@", StringComparison.Ordinal) && h.Contains("UilmStoredFileRepository.cs", StringComparison.Ordinal))))
        {
            CorpusBuilder.Mutates("GET", r.Entry.Area, r.Entry.Template, Allow).Should().BeTrue($"{r.Entry.Template} reaches UilmStoredFileRepository.MarkLiveAsync");
        }

        foreach (var r in Scan.Value.Where(r => r.DeepHits.Any(h => h.StartsWith("MarkLiveAsync@", StringComparison.Ordinal) && h.Contains("DataGateway.DomainService", StringComparison.Ordinal))))
        {
            // Reviewed safe for its MarkLiveAsync, or denied for something else it reaches (a unique index by name) with
            // that review kept in the reason.
            var safe = Allow.SafeGets.SingleOrDefault(s => s.Area == r.Entry.Area && s.Template == r.Entry.Template)?.Reason;
            var denied = Allow.DeniedGets.SingleOrDefault(s => s.Area == r.Entry.Area && s.Template == r.Entry.Template)?.Reason;
            (safe ?? denied).Should().Contain("SchemaDefinitionService.MarkLiveAsync sets IsLive on the response from the live-schema catalog", r.Entry.Template);
        }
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
        var flagged = Scan.Value.Where(r => !r.Resolved || r.Evidence.Count > 0 || r.DeepHits.Count > 0).Select(r => $"{r.Entry.Area} {r.Entry.Template}").ToHashSet();

        Allow.SafeGets.Should().NotBeEmpty();
        foreach (var safe in Allow.SafeGets)
        {
            safe.Reason.Should().NotBeNullOrWhiteSpace(safe.Template);
            Snapshot.Should().Contain(e => e.Area == safe.Area && e.Method == "GET" && e.Template == safe.Template);
            CorpusBuilder.Mutates("GET", safe.Area, safe.Template, Allow).Should().BeFalse(safe.Template + " is on both lists");
            flagged.Should().Contain($"{safe.Area} {safe.Template}", "a safe entry the scan no longer flags (or cannot resolve) is stale");
        }
    }
}
