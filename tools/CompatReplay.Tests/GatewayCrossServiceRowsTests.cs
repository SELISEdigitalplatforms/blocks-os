using CompatReplay;
using FluentAssertions;

namespace CompatReplay.Tests;

/// <summary>
/// <c>entry:gateway</c> rows for routes reached through another area's gateway path (os host <c>/api/Key/*</c> to
/// localization, the old data console's <c>/api/Log/*</c> to os): <c>/&lt;host&gt;/v4/&lt;route&gt;</c>, compared as the
/// owning area: the old side is the owner's own gateway path (<c>/&lt;owner&gt;/v4/&lt;route&gt;</c>, what the old gateway
/// served for that request), so a row checks that the fallback answers as the owner does and adds no expected
/// differences. They follow the Api's gateway fallback, the old hosts' default rule: a route the host does not serve goes
/// to os when os serves it, else to the one other area (logic yields to one other).
/// </summary>
public sealed class GatewayCrossServiceRowsTests
{
    private static readonly ReadAllowlist Reviewed = ReadAllowlist.Default;

    private static SnapshotEntry Entry(string area, string method, string template) => new(area, method, template, false, "test");

    private static List<ReplayRequest> CrossRows(IReadOnlyList<ReplayRequest> requests) =>
        [.. requests.Where(r => r.Tags!.Any(t => t.StartsWith("gateway-via:", StringComparison.Ordinal)))];

    [Fact]
    public void A_route_gets_a_gateway_row_through_every_host_that_does_not_serve_it_and_does_not_steal_it()
    {
        var requests = CorpusBuilder.Build(
            [
                Entry("os", "POST", "api/Log/GetLogs"),
                Entry("localization", "POST", "api/Key/Gets"),
                Entry("data", "GET", "api/Log/Own"), // data's own: the data host keeps it
                Entry("monitor", "GET", "api/Log/Own"), // and monitor's: two non-os areas, no single owner elsewhere
                Entry("logic", "GET", "api/Health/Ping"),
                Entry("monitor", "GET", "api/Health/Ping"), // logic yields to monitor
            ],
            null, null, Reviewed, gatewayCrossServiceRows: true).Requests;

        CrossRows(requests).Select(r => $"{r.Method} {r.OldUrl} -> {r.NewUrl} {r.Area} {string.Join(',', r.Tags!)}").Should().BeEquivalentTo(
            "POST /os/v4/Log/GetLogs -> /data/v4/Log/GetLogs os entry:gateway,gateway-via:data",
            "POST /os/v4/Log/GetLogs -> /localization/v4/Log/GetLogs os entry:gateway,gateway-via:localization",
            "POST /os/v4/Log/GetLogs -> /logic/v4/Log/GetLogs os entry:gateway,gateway-via:logic",
            "POST /os/v4/Log/GetLogs -> /monitor/v4/Log/GetLogs os entry:gateway,gateway-via:monitor",
            "POST /localization/v4/Key/Gets -> /os/v4/Key/Gets localization entry:gateway,gateway-via:os",
            "POST /localization/v4/Key/Gets -> /data/v4/Key/Gets localization entry:gateway,gateway-via:data",
            "POST /localization/v4/Key/Gets -> /logic/v4/Key/Gets localization entry:gateway,gateway-via:logic",
            "POST /localization/v4/Key/Gets -> /monitor/v4/Key/Gets localization entry:gateway,gateway-via:monitor",
            "GET /monitor/v4/Health/Ping -> /os/v4/Health/Ping monitor entry:gateway,gateway-via:os",
            "GET /monitor/v4/Health/Ping -> /data/v4/Health/Ping monitor entry:gateway,gateway-via:data",
            "GET /monitor/v4/Health/Ping -> /localization/v4/Health/Ping monitor entry:gateway,gateway-via:localization");
    }

    [Fact]
    public void No_cross_rows_unless_asked()
    {
        var requests = CorpusBuilder.Build([Entry("os", "POST", "api/Log/GetLogs"), Entry("localization", "POST", "api/Key/Gets")], null, null, Reviewed).Requests;

        CrossRows(requests).Should().BeEmpty();
    }

    [Fact]
    public void The_real_snapshots_give_the_known_cross_service_rows_and_never_a_hosts_own_route()
    {
        var snapshot = CorpusBuilder.LoadSnapshot(CorpusBuilderTests.SnapshotDir);

        var rows = CrossRows(CorpusBuilder.Build(snapshot, null, null, Reviewed, gatewayCrossServiceRows: true).Requests);

        rows.Should().Contain(r => r.Method == "POST" && r.NewUrl == "/data/v4/Log/GetLogs" && r.OldUrl == "/os/v4/Log/GetLogs");
        rows.Should().Contain(r => r.Method == "DELETE" && r.NewUrl == "/data/v4/Notification/Delete" && r.OldUrl == "/os/v4/Notification/Delete");
        rows.Should().Contain(r => r.Method == "POST" && r.NewUrl == "/data/v4/captcha/save" && r.OldUrl == "/os/v4/captcha/save");
        rows.Should().Contain(r => r.Method == "POST" && r.NewUrl == "/os/v4/Key/Gets" && r.OldUrl == "/localization/v4/Key/Gets");
        rows.Should().OnlyContain(r => r.Tags!.Contains("entry:gateway"));
        foreach (var row in rows)
        {
            var host = row.NewUrl.Split('/')[1];
            var route = row.NewUrl[(host.Length + "//v4/".Length)..];
            row.Tags.Should().Contain("gateway-via:" + host);
            // Old side: the owner's own gateway path, the request the old gateway served; new side: through the host.
            row.OldUrl.Should().Be($"/{row.Area}/v4/{route}", row.NewUrl);
            snapshot.Should().NotContain(e => e.Area == host && RouteTemplates.Match(e.Template, "api/" + route) != null, row.NewUrl);
        }

        // One row per (route, host the fallback sends to its owner); the count pins that the old-URL change added or
        // dropped nothing (1,761 with the GET scan's write marks, the same rows).
        rows.Should().HaveCount(1761);
    }
}
