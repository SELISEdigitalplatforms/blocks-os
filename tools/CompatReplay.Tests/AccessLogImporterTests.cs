using CompatReplay;
using FluentAssertions;

namespace CompatReplay.Tests;

public sealed class AccessLogImporterTests
{
    private static readonly SnapshotEntry[] Snapshot =
    [
        new("os", "GET", "api/Actions/Gets", false, "t"),
        new("os", "POST", "api/Project/Get", false, "t"),
        new("data", "GET", "api/gateway/{entity:schemaName}/{itemId}", false, "t"),
        new("data", "POST", "api/gateway", false, "t"),
        new("localization", "GET", "api/Key/Gets", true, "t"),
        new("logic", "POST", "api/fn/{functionId}/{**path}", true, "t"),
        new("logic", "GET", "api/Key/Gets", true, "t"),
        new("monitor", "GET", "api/Monitor/GetMonitorList", false, "t"),
        new("os", "GET", "api/Logic/Something", false, "t"),
    ];

    private static ImportResult Import(string client, string log, int top = 50) =>
        AccessLogImporter.Import([new LogSource(client, new StringReader(log))], Snapshot, top);

    [Fact]
    public void Reads_nginx_combined_lines_and_keeps_method_and_path_only()
    {
        const string log =
            """
            10.0.0.1 - - [17/Nov/2026:10:00:00 +0000] "GET /api/Actions/Gets?token=SECRET123&x=1 HTTP/1.1" 200 512 "-" "curl/8" 0.003
            10.0.0.2 - - [17/Nov/2026:10:00:01 +0000] "GET /api/Actions/Gets HTTP/2.0" 200 512 "https://app/" "Mozilla" 0.003
            10.0.0.2 - - [17/Nov/2026:10:00:02 +0000] "POST /api/Project/Get HTTP/1.1" 200 12 "-" "x" 0.001
            """;

        var result = Import("acme", log);

        result.Usage.Should().BeEquivalentTo(
        [
            new UsageEntry("acme", "os", "GET", "api/Actions/Gets", 2),
            new UsageEntry("acme", "os", "POST", "api/Project/Get", 1),
        ]);
        System.Text.Json.JsonSerializer.Serialize(result).Should().NotContain("SECRET123").And.NotContain("10.0.0.1");
    }

    [Fact]
    public void Reads_plain_lines_with_an_optional_leading_count()
    {
        var result = Import("acme", "GET /api/Actions/Gets\n12 GET /api/Actions/Gets\n\n# comment\n3 POST /api/Project/Get\n");

        result.Usage.Should().BeEquivalentTo(
        [
            new UsageEntry("acme", "os", "GET", "api/Actions/Gets", 13),
            new UsageEntry("acme", "os", "POST", "api/Project/Get", 3),
        ]);
    }

    [Fact]
    public void Reads_json_lines_with_method_and_a_path_like_field()
    {
        var log = """
            {"method":"GET","uri":"/api/Actions/Gets?a=b","status":200,"authorization":"Bearer ZZZ","client_ip":"1.2.3.4"}
            {"request_method":"POST","path":"/api/Project/Get","bytes":9}
            {"nothing":"useful"}
            """;

        var result = Import("acme", log);

        result.Usage.Should().HaveCount(2);
        System.Text.Json.JsonSerializer.Serialize(result).Should().NotContain("ZZZ").And.NotContain("1.2.3.4");
    }

    [Fact]
    public void Maps_gateway_new_and_legacy_forms_to_the_area_and_template()
    {
        var log = string.Join('\n',
            "GET /data/v4/gateway/Person/abc-123",
            "GET /api/data/gateway/Person/abc-123",
            "GET /api/gateway/Person/abc-123",
            "POST /api/fn/f1/some/deep/path",
            "GET https://api.example.com/localization/v4/Key/Gets?x=1");

        var result = Import("acme", log);

        result.Usage.Should().Contain(new UsageEntry("acme", "data", "GET", "api/gateway/{entity:schemaName}/{itemId}", 3));
        result.Usage.Should().Contain(new UsageEntry("acme", "logic", "POST", "api/fn/{functionId}/{**path}", 1));
        result.Usage.Should().Contain(new UsageEntry("acme", "localization", "GET", "api/Key/Gets", 1));
    }

    [Fact]
    public void A_legacy_path_served_by_two_non_os_areas_is_ambiguous_not_guessed()
    {
        var result = Import("acme", "GET /api/Key/Gets");

        result.Usage.Should().BeEmpty();
        result.Unmatched.Should().ContainSingle().Which.Path.Should().Be("/api/Key/{x}");
    }

    [Fact]
    public void Unmatched_paths_keep_two_segments_and_mask_the_rest_so_no_token_leaks()
    {
        var log = "GET /api/hooks/0123456789abcdef0123456789abcdef/run\nGET /api/orders/42/items/7\nGET /api/Nothing/Here\nGET /api/Short\nGET /secret-token-abc/x/y";

        var result = Import("acme", log);

        result.Unmatched.Select(u => u.Path).Should().BeEquivalentTo("/api/hooks/{x}", "/api/orders/{x}", "/api/Nothing/{x}", "/api/Short", "/secret-token-abc/x/{x}");
    }

    [Fact]
    public void An_area_named_segment_that_finds_no_candidate_falls_back_to_the_legacy_reading()
    {
        // /api/Monitor/... looks like the monitor area, but api/GetMonitorList is no monitor route; the controller is called Monitor.
        var result = Import("acme", "GET /api/Monitor/GetMonitorList\nGET /api/Logic/Something");

        result.Usage.Should().BeEquivalentTo(
        [
            new UsageEntry("acme", "monitor", "GET", "api/Monitor/GetMonitorList", 1),
            new UsageEntry("acme", "os", "GET", "api/Logic/Something", 1),
        ]);
        result.Unmatched.Should().BeEmpty();
    }

    [Fact]
    public void A_matching_path_with_the_wrong_verb_is_unmatched()
    {
        Import("acme", "DELETE /api/Actions/Gets").Usage.Should().BeEmpty();
    }

    [Fact]
    public void Keeps_only_the_most_called_entries_per_client()
    {
        var log = "5 GET /api/Actions/Gets\n9 POST /api/Project/Get\n1 POST /api/gateway";

        var result = Import("acme", log, top: 2);

        result.Usage.Select(u => u.Template).Should().Equal("api/Project/Get", "api/Actions/Gets");
    }

    [Fact]
    public void Clients_are_counted_separately()
    {
        var result = AccessLogImporter.Import(
            [new LogSource("a", new StringReader("GET /api/Actions/Gets")), new LogSource("b", new StringReader("GET /api/Actions/Gets\nGET /api/Actions/Gets"))],
            Snapshot, 50);

        result.Usage.Should().BeEquivalentTo([new UsageEntry("a", "os", "GET", "api/Actions/Gets", 1), new UsageEntry("b", "os", "GET", "api/Actions/Gets", 2)]);
    }
}
