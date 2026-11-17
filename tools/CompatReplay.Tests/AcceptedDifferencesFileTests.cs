using CompatReplay;
using FluentAssertions;

namespace CompatReplay.Tests;

/// <summary>The shipped accepted-differences.json: the intentional differences of design 7.1, 7.4 and 11.1.</summary>
public sealed class AcceptedDifferencesFileTests
{
    private static readonly AcceptedDifferences Seed =
        AcceptedDifferences.Load(Path.Combine(CorpusBuilderTests.RepoRoot(), "tools", "CompatReplay", "accepted-differences.json"));

    private static ReplayRequest Request(string area, string method, string oldUrl, string newUrl, Dictionary<string, string>? headers = null) =>
        new(area, method, oldUrl, newUrl, headers ?? [], null, false);

    private static CompareResult Result(int oldStatus, int newStatus) => new([], oldStatus, newStatus);

    private static string? Find(ReplayRequest request, int oldStatus, int newStatus, Difference difference) =>
        Seed.Find(request, Result(oldStatus, newStatus), difference)?.Id;

    [Fact]
    public void Lists_the_six_seeded_ids_each_with_a_description()
    {
        Seed.Entries.Select(e => e.Id).Should().BeEquivalentTo(
            "sec-fetch-site-cross-site-cookie", "wrong-verb-405", "unknown-api-path-404",
            "merged-console-csp", "graph-log-request-line", "log-categories");
        Seed.Entries.Should().OnlyContain(e => !string.IsNullOrWhiteSpace(e.Description));
    }

    [Fact]
    public void A_cross_site_request_with_a_cookie_may_lose_the_promotion()
    {
        var request = Request("data", "GET", "/api/Things", "/api/data/Things", new() { ["Cookie"] = "h=1", ["Sec-Fetch-Site"] = "cross-site" });

        Find(request, 200, 401, new Difference(DifferenceKind.Status, "status")).Should().Be("sec-fetch-site-cross-site-cookie");
        Find(request with { Headers = new Dictionary<string, string> { ["Cookie"] = "h=1", ["Sec-Fetch-Site"] = "same-origin" } },
            200, 401, new Difference(DifferenceKind.Status, "status")).Should().BeNull();
    }

    [Theory]
    [InlineData("os")]
    [InlineData("localization")]
    [InlineData("monitor")]
    public void Spa_areas_answer_405_for_a_wrong_verb_and_404_for_an_unknown_path(string area)
    {
        var request = Request(area, "PUT", "/api/x", $"/api/{area}/x");

        Find(request, 200, 405, new Difference(DifferenceKind.Status, "status")).Should().Be("wrong-verb-405");
        Find(request, 200, 405, new Difference(DifferenceKind.Header, "Content-Type")).Should().Be("wrong-verb-405");
        Find(request, 200, 404, new Difference(DifferenceKind.Status, "status")).Should().Be("unknown-api-path-404");
    }

    [Fact]
    public void Data_and_logic_do_not_get_the_spa_exceptions_and_other_status_changes_stay_unexpected()
    {
        Find(Request("data", "PUT", "/api/x", "/api/data/x"), 200, 405, new Difference(DifferenceKind.Status, "status")).Should().BeNull();
        Find(Request("os", "GET", "/api/x", "/api/os/x"), 200, 500, new Difference(DifferenceKind.Status, "status")).Should().BeNull();
        Find(Request("os", "GET", "/api/x", "/api/os/x"), 404, 200, new Difference(DifferenceKind.Status, "status")).Should().BeNull();
    }

    [Fact]
    public void The_console_csp_may_differ_only_to_the_merged_form()
    {
        var request = Request("monitor", "GET", "/", "/");

        Find(request, 200, 200, new Difference(DifferenceKind.Header, "Content-Security-Policy",
            "default-src 'self'", "default-src 'self' https://monitor.example; object-src 'none'")).Should().Be("merged-console-csp");
        Find(request, 200, 200, new Difference(DifferenceKind.Header, "Content-Security-Policy", "default-src 'self'", "default-src *"))
            .Should().BeNull("a CSP without object-src 'none' is not the merged form");
        Find(Request("monitor", "GET", "/api/x", "/api/monitor/x"), 200, 200, new Difference(DifferenceKind.Header, "Content-Security-Policy",
            "a", "object-src 'none'")).Should().BeNull("only console pages outside /api");
    }

    [Fact]
    public void Graph_log_history_text_may_show_the_new_gateway_path()
    {
        var request = Request("data", "GET", "/api/graph-log/history", "/api/data/graph-log/history");

        Find(request, 200, 200, new Difference(DifferenceKind.Body, "$.items[0].requestLine")).Should().Be("graph-log-request-line");
        Find(Request("data", "GET", "/api/Other", "/api/data/Other"), 200, 200, new Difference(DifferenceKind.Body, "$.items[0].requestLine")).Should().BeNull();
    }

    [Fact]
    public void Log_and_trace_answers_may_name_the_new_service()
    {
        Find(Request("os", "POST", "/api/Log/GetLogs", "/api/os/Log/GetLogs"), 200, 200, new Difference(DifferenceKind.Body, "$.logs[0].serviceName"))
            .Should().Be("log-categories");
        Find(Request("os", "GET", "/api/Trace/GetBlocksServices", "/api/os/Trace/GetBlocksServices"), 200, 200, new Difference(DifferenceKind.Body, "$[0]"))
            .Should().Be("log-categories");
    }
}
