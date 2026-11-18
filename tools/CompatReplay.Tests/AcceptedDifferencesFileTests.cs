using CompatReplay;
using FluentAssertions;

namespace CompatReplay.Tests;

/// <summary>The shipped accepted-differences.json: the intentional differences of design 7.1, 7.4 and 11.1.</summary>
public sealed class AcceptedDifferencesFileTests
{
    private static readonly AcceptedDifferences Seed =
        AcceptedDifferences.Load(Path.Combine(CorpusBuilderTests.RepoRoot(), "tools", "CompatReplay", "accepted-differences.json"));

    private static ReplayRequest Request(string area, string method, string oldUrl, string newUrl, Dictionary<string, string>? headers = null, params string[] tags) =>
        new(area, method, oldUrl, newUrl, headers ?? [], null, false, tags);

    private static CompareResult Result(int oldStatus, int newStatus, string oldContentType = "text/html") =>
        new([], oldStatus, newStatus, new Dictionary<string, string> { ["Content-Type"] = oldContentType });

    private static string? Find(ReplayRequest request, CompareResult result, Difference difference) =>
        Seed.Find(request, result, difference)?.Id;

    private static string? Find(ReplayRequest request, int oldStatus, int newStatus, Difference difference) =>
        Find(request, Result(oldStatus, newStatus), difference);

    private static readonly Difference StatusDiff = new(DifferenceKind.Status, "status");

    [Fact]
    public void Lists_the_seven_seeded_ids_each_with_a_description()
    {
        Seed.Entries.Select(e => e.Id).Should().BeEquivalentTo(
            "sec-fetch-site-cross-site-cookie", "wrong-verb-405", "unknown-api-path-404",
            "merged-console-csp", "graph-log-request-line", "log-categories", "people-search-regex-escape");
        Seed.Entries.Should().OnlyContain(e => !string.IsNullOrWhiteSpace(e.Description));
    }

    [Fact]
    public void A_cross_site_request_with_a_cookie_may_lose_the_promotion()
    {
        var request = Request("data", "GET", "/api/Things", "/api/data/Things", new() { ["Cookie"] = "${H}", ["Sec-Fetch-Site"] = "cross-site" });

        Find(request, 200, 401, StatusDiff).Should().Be("sec-fetch-site-cross-site-cookie");
        Find(request with { Headers = new Dictionary<string, string> { ["Cookie"] = "${H}", ["Sec-Fetch-Site"] = "same-origin" } }, 200, 401, StatusDiff).Should().BeNull();
    }

    [Theory]
    [InlineData("os")]
    [InlineData("localization")]
    [InlineData("monitor")]
    public void Spa_areas_answer_405_for_a_tagged_wrong_verb_and_404_for_a_tagged_unknown_path(string area)
    {
        var wrongVerb = Request(area, "PUT", "/api/x", $"/api/{area}/x", null, "wrong-verb");
        var unknown = Request(area, "GET", "/api/compat-unknown-path", $"/api/{area}/compat-unknown-path", null, "unknown-path");

        Find(wrongVerb, 200, 405, StatusDiff).Should().Be("wrong-verb-405");
        Find(wrongVerb, 200, 405, new Difference(DifferenceKind.Header, "Content-Type")).Should().Be("wrong-verb-405");
        Find(unknown, 200, 404, StatusDiff).Should().Be("unknown-api-path-404");
    }

    [Fact]
    public void An_untagged_real_endpoint_going_from_200_to_404_or_405_stays_unexpected()
    {
        var real = Request("os", "GET", "/api/Actions/Gets", "/api/os/Actions/Gets", null, "snapshot");

        Find(real, 200, 404, StatusDiff).Should().BeNull();
        Find(real, 200, 405, StatusDiff).Should().BeNull();
        Find(Request("os", "GET", "/api/x", "/api/os/x"), 200, 404, StatusDiff).Should().BeNull();
    }

    [Fact]
    public void The_status_exceptions_need_the_old_answer_to_have_been_html()
    {
        var unknown = Request("os", "GET", "/api/compat-unknown-path", "/api/os/compat-unknown-path", null, "unknown-path");
        var wrongVerb = Request("os", "PUT", "/api/x", "/api/os/x", null, "wrong-verb");

        Find(unknown, Result(200, 404, "application/json"), StatusDiff).Should().BeNull("a JSON 200 is a real endpoint answering");
        Find(wrongVerb, Result(200, 405, "application/json"), StatusDiff).Should().BeNull();
        Find(unknown, Result(200, 404, "text/html; charset=utf-8"), StatusDiff).Should().Be("unknown-api-path-404");
    }

    [Fact]
    public void Data_and_logic_do_not_get_the_spa_exceptions_and_other_status_changes_stay_unexpected()
    {
        Find(Request("data", "PUT", "/api/x", "/api/data/x", null, "wrong-verb"), 200, 405, StatusDiff).Should().BeNull();
        Find(Request("os", "GET", "/api/x", "/api/os/x", null, "unknown-path"), 200, 500, StatusDiff).Should().BeNull();
        Find(Request("os", "GET", "/api/x", "/api/os/x", null, "unknown-path"), 404, 200, StatusDiff).Should().BeNull();
    }

    private static readonly ReplayRequest Console = Request("monitor", "GET", "/", "/", null, "console");

    private static Difference Csp(string oldValue, string newValue) =>
        new(DifferenceKind.Header, "Content-Security-Policy", oldValue, newValue);

    [Fact]
    public void The_console_csp_may_differ_only_to_a_superset_that_adds_object_src_none()
    {
        Find(Console, 200, 200, Csp("default-src 'self'; script-src 'self'", "default-src 'self' https://monitor.example; script-src 'self' https://m.example; object-src 'none'"))
            .Should().Be("merged-console-csp");
    }

    [Fact]
    public void A_console_csp_that_drops_a_source_or_lacks_object_src_none_is_unexpected()
    {
        Find(Console, 200, 200, Csp("default-src 'self' https://a.example", "default-src 'self'; object-src 'none'")).Should().BeNull("a source was dropped");
        Find(Console, 200, 200, Csp("default-src 'self'", "default-src 'self' https://x")).Should().BeNull("no object-src 'none'");
        Find(Console, 200, 200, Csp("default-src 'self'; frame-src 'self'", "default-src 'self'; object-src 'none'")).Should().BeNull("a directive was dropped");
        Find(Request("monitor", "GET", "/api/x", "/api/monitor/x"), 200, 200, Csp("a", "a object-src 'none'")).Should().BeNull("not a console row");
    }

    [Fact]
    public void Logic_people_search_with_regex_metacharacters_may_answer_differently_on_tagged_rows_only()
    {
        // docs/decisions-phase5-b1.md: logic's People/Gets escapes the search term (Regex.Escape), so a term with regex
        // metacharacters is matched as text. Normal terms must still give the same answer: untagged rows stay unexpected.
        var tagged = Request("logic", "POST", "/api/People/Gets", "/api/logic/People/Gets", null, "regex-metachar-search");
        var body = new Difference(DifferenceKind.Body, "$.data[0].email");

        Find(tagged, 200, 200, body).Should().Be("people-search-regex-escape");
        Find(tagged, 500, 200, StatusDiff).Should().Be("people-search-regex-escape", "a catastrophic pattern no longer times out");
        Find(Request("logic", "POST", "/api/People/Gets", "/api/logic/People/Gets"), 200, 200, body).Should().BeNull("only tagged rows");
        Find(Request("os", "POST", "/api/People/Gets", "/api/os/People/Gets", null, "regex-metachar-search"), 200, 200, body)
            .Should().BeNull("os's People/Gets did not change");
    }

    [Fact]
    public void Graph_log_history_may_show_the_new_gateway_path_in_operation_query_only()
    {
        var request = Request("data", "GET", "/api/graph-log/history", "/api/data/graph-log/history", null, "graph-log-history");

        Find(request, 200, 200, new Difference(DifferenceKind.Body, "$.data.items[0].operationQuery")).Should().Be("graph-log-request-line");
        Find(request, 200, 200, new Difference(DifferenceKind.Body, "$.data.items[0].duration")).Should().BeNull();
        Find(request, 200, 200, new Difference(DifferenceKind.Body, "$.data.items[0].operationQueryExtra")).Should().BeNull("the path is anchored");
        Find(Request("data", "GET", "/api/graph-log/history", "/api/data/graph-log/history"), 200, 200,
            new Difference(DifferenceKind.Body, "$.data.items[0].operationQuery")).Should().BeNull("only tagged rows");
    }

    [Fact]
    public void Service_lists_may_name_the_new_api_and_workers_only()
    {
        var request = Request("os", "GET", "/api/Log/GetBlocksServices", "/api/os/Log/GetBlocksServices", null, "log-services");

        Find(request, 200, 200, new Difference(DifferenceKind.Body, "$[0].apiServiceName")).Should().Be("log-categories");
        Find(request, 200, 200, new Difference(DifferenceKind.Body, "$[1].workerServiceNames[2]")).Should().Be("log-categories");
        Find(request, 200, 200, new Difference(DifferenceKind.Body, "$[0].label")).Should().BeNull();
        Find(request, 200, 200, new Difference(DifferenceKind.Body, "$.length")).Should().BeNull();
        Find(Request("os", "GET", "/api/Log/GetBlocksServices", "/api/os/Log/GetBlocksServices"), 200, 200,
            new Difference(DifferenceKind.Body, "$[0].apiServiceName")).Should().BeNull("only tagged rows");
    }
}
