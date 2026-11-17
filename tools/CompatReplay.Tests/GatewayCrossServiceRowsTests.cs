using CompatReplay;
using FluentAssertions;

namespace CompatReplay.Tests;

/// <summary>
/// <c>entry:gateway</c> rows for the paths an old host's ingress sent to another service (os host <c>/api/Key/*</c> to
/// localization, data host <c>/api/Log/*</c> to os): <c>/&lt;old host area&gt;/v4/&lt;route&gt;</c>, compared as the owning
/// area. The rules are the old-ingress reference table the alias-table tool and the Api read
/// (<c>tools/alias-table/examples</c>); the os host's rule is the legacy os-host rule.
/// </summary>
public sealed class GatewayCrossServiceRowsTests
{
    private static readonly ReadAllowlist Reviewed = ReadAllowlist.Default;

    private static SnapshotEntry Entry(string area, string method, string template) => new(area, method, template, false, "test");

    private static List<ReplayRequest> CrossRows(IReadOnlyList<ReplayRequest> requests) =>
        [.. requests.Where(r => r.Tags!.Any(t => t.StartsWith("gateway-via:", StringComparison.Ordinal)))];

    [Fact]
    public void A_route_an_old_host_ingress_sent_to_another_service_gets_a_gateway_row_on_that_host()
    {
        var requests = CorpusBuilder.Build(
            [
                Entry("os", "POST", "api/Log/GetLogs"),
                Entry("os", "GET", "api/Project/Get"),
                Entry("localization", "POST", "api/Key/Gets"),
                Entry("data", "GET", "api/gateway"),
                Entry("data", "GET", "api/Log/Own"), // data serves it: area routes win, no cross row
                Entry("monitor", "GET", "api/Log/Monitor"), // under data's rule, but not os: the one other area
            ],
            null, null, Reviewed, oldHostRules: [new OldHostRule("data", "/api"), new OldHostRule("data", "/api/Log")]).Requests;

        CrossRows(requests).Select(r => $"{r.Method} {r.OldUrl} {r.Area} {string.Join(',', r.Tags!)}").Should().BeEquivalentTo(
            "POST /data/v4/Log/GetLogs os entry:gateway,gateway-via:data",
            "GET /data/v4/Log/Monitor monitor entry:gateway,gateway-via:data",
            "POST /os/v4/Key/Gets localization entry:gateway,gateway-via:os",
            "GET /os/v4/gateway data entry:gateway,gateway-via:os",
            "GET /os/v4/Log/Own data entry:gateway,gateway-via:os",
            "GET /os/v4/Log/Monitor monitor entry:gateway,gateway-via:os");
        CrossRows(requests).Should().OnlyContain(r => r.OldUrl == r.NewUrl);
    }

    [Fact]
    public void No_cross_rows_without_the_old_ingress_table()
    {
        var requests = CorpusBuilder.Build([Entry("os", "POST", "api/Log/GetLogs"), Entry("localization", "POST", "api/Key/Gets")], null, null, Reviewed).Requests;

        CrossRows(requests).Should().BeEmpty();
    }

    [Fact]
    public void Prefixes_match_whole_segments_case_sensitively_as_nginx_did()
    {
        var requests = CorpusBuilder.Build(
            [Entry("os", "GET", "api/Logs/All"), Entry("os", "GET", "api/log/lower"), Entry("os", "GET", "api/Log")],
            null, null, Reviewed, oldHostRules: [new OldHostRule("data", "/api/Log")]).Requests;

        CrossRows(requests).Where(r => r.OldUrl.StartsWith("/data/", StringComparison.Ordinal)).Select(r => r.OldUrl)
            .Should().Equal("/data/v4/Log");
    }

    [Fact]
    public void The_real_snapshots_and_old_ingress_table_give_the_known_cross_service_rows()
    {
        var root = CorpusBuilderTests.RepoRoot();
        var rules = OldHostRules.Load(Path.Combine(root, "tools", "alias-table", "examples"));
        var snapshot = CorpusBuilder.LoadSnapshot(CorpusBuilderTests.SnapshotDir);

        var rows = CrossRows(CorpusBuilder.Build(snapshot, null, null, Reviewed, oldHostRules: rules).Requests);

        rows.Should().Contain(r => r.Method == "POST" && r.OldUrl == "/data/v4/Log/GetLogs" && r.Area == "os");
        rows.Should().Contain(r => r.Method == "POST" && r.OldUrl == "/data/v4/Notification/Save" && r.Area == "os");
        rows.Should().Contain(r => r.Method == "POST" && r.OldUrl == "/os/v4/Key/Gets" && r.Area == "localization");
        rows.Should().OnlyContain(r => r.Tags!.Contains("entry:gateway"));
        // Never a path the old host's own area serves.
        foreach (var row in rows)
        {
            var host = row.OldUrl.Split('/')[1];
            var route = "api/" + row.OldUrl[(host.Length + "//v4/".Length)..];
            snapshot.Should().NotContain(e => e.Area == host && RouteTemplates.Match(e.Template, route) != null, row.OldUrl);
        }
    }
}
