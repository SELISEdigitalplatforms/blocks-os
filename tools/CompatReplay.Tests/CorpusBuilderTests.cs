using System.Text;
using CompatReplay;
using FluentAssertions;

namespace CompatReplay.Tests;

public sealed class CorpusBuilderTests
{
    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "server", "Blocks.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    internal static string SnapshotDir => Path.Combine(RepoRoot(), "server", "tests", "Api.Tests", "Parity", "snapshot");

    private static SnapshotEntry Entry(string area, string method, string template, bool anonymous = false) =>
        new(area, method, template, anonymous, "test");

    private static IReadOnlyList<ReplayRequest> Build(params SnapshotEntry[] entries) =>
        CorpusBuilder.Build(entries, null, null, Reviewed).Requests;

    [Fact]
    public void An_api_endpoint_maps_to_its_area_prefix_and_a_read_does_not_mutate()
    {
        var request = Build(Entry("os", "GET", "api/Actions/Gets")).Single(r => r.Tags?.Contains("snapshot") == true);

        request.Area.Should().Be("os");
        request.OldUrl.Should().Be("/api/Actions/Gets");
        request.NewUrl.Should().Be("/api/os/Actions/Gets");
        request.Mutates.Should().BeFalse();
    }

    [Fact]
    public void Host_level_paths_keep_their_path_and_ses_and_monitor_health_move_as_the_design_says()
    {
        var requests = Build(
            Entry("os", "GET", "ping", true),
            Entry("logic", "POST", "SesEvents/Receive", true),
            Entry("monitor", "GET", "health/databases"));

        requests.Single(r => r.OldUrl == "/ping").NewUrl.Should().Be("/ping");
        var ses = requests.Single(r => r.OldUrl == "/SesEvents/Receive");
        ses.NewUrl.Should().Be("/logic/SesEvents/Receive");
        ses.Tags.Should().Contain("manual");
        requests.Single(r => r.OldUrl == "/health/databases").NewUrl.Should().Be("/api/monitor/health/databases");
    }

    [Fact]
    public void Route_parameters_get_fixture_values_matching_their_constraint()
    {
        var requests = Build(
            Entry("data", "GET", "api/gateway/{entity:schemaName}/{itemId}"),
            Entry("logic", "GET", "api/Proxies/{proxyId:guid}"),
            Entry("logic", "GET", "api/fn/{functionId}/{**path}"),
            Entry("monitor", "GET", "api/Things/{page:int}"));

        requests.Should().OnlyContain(r => !r.OldUrl.Contains('{') && !r.NewUrl.Contains('{') && !r.OldUrl.Contains('}'));
        requests.Single(r => r.OldUrl.StartsWith("/api/Proxies/") && r.Tags!.Contains("snapshot")).OldUrl.Should().MatchRegex("^/api/Proxies/[0-9a-f-]{36}$");
        requests.Single(r => r.OldUrl.StartsWith("/api/Things/") && r.Tags!.Contains("snapshot")).OldUrl.Should().Be("/api/Things/1");
        requests.Single(r => r.OldUrl.StartsWith("/api/fn/") && r.Tags!.Contains("snapshot")).OldUrl.Should().Contain("/api/fn/compat-fixture/");
    }

    private static readonly ReadAllowlist Reviewed = ReadAllowlist.Parse("""
        { "reads": [ { "area": "os", "method": "POST", "template": "api/X/GetList" }, { "area": "os", "method": "POST", "template": "api/X/Gets" } ],
          "excluded": [] }
        """);

    [Theory]
    [InlineData("DELETE", "api/X/Remove", true)]
    [InlineData("PUT", "api/X/Put", true)]
    [InlineData("PATCH", "api/X/Patch", true)]
    [InlineData("POST", "api/X/Update", true)]
    [InlineData("POST", "api/X/GetOrCreate", true)]
    [InlineData("POST", "api/X/GetListUnreviewed", true)]
    [InlineData("POST", "files/GetPreSignedUrlForUpload", true)]
    [InlineData("POST", "api/files/get-pre-signed-url-for-upload", true)]
    [InlineData("POST", "api/X/GetList", false)]
    [InlineData("POST", "api/X/Gets", false)]
    [InlineData("GET", "api/X/Delete", false)]
    [InlineData("HEAD", "api/X/Anything", false)]
    [InlineData("GET", "api/Health/Ping/{itemId}", true)]
    [InlineData("GET", "api/Deployment/AccessToken", true)]
    [InlineData("GET", "api/Release/AccessToken", true)]
    [InlineData("GET", "api/Project/GetTokenValidationParameters", true)]
    [InlineData("GET", "api/objects/download-zip", true)]
    [InlineData("GET", "api/fn/{functionId}/{**path}", true)]
    [InlineData("GET", "api/Migration/GetMigrationStatus", true)]
    [InlineData("GET", "api/Release/GetRepos", true)]
    public void Reads_are_an_allow_list_for_posts_and_a_deny_list_for_gets(string method, string template, bool mutates)
    {
        CorpusBuilder.Mutates(method, "os", template, Reviewed).Should().Be(mutates);
    }

    [Fact]
    public void The_signalr_hub_is_denied_even_when_it_is_a_framework_endpoint_checked_by_hand()
    {
        var allow = ReadAllowlist.Parse("{}");
        var unresolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "logic api/notificationHub" };

        CorpusBuilder.IsFrameworkGet("api/notificationHub").Should().BeFalse();
        CorpusBuilder.Mutates("GET", "logic", "api/notificationHub", allow).Should().BeTrue("a GET there is negotiate or long-poll; SignalR is checked manually per design 11.1");
        CorpusBuilder.Mutates("GET", "logic", "api/notificationHub", allow, unresolved).Should().BeTrue();
        CorpusBuilder.Mutates("GET", "logic", "api/NotificationHub", allow).Should().BeTrue();
        Build(Entry("logic", "GET", "api/notificationHub")).Where(r => r.Tags!.Contains("snapshot")).Should().OnlyContain(r => r.Mutates);
    }

    [Fact]
    public void The_graphql_gateway_is_a_reviewed_safe_read_not_a_framework_exemption()
    {
        CorpusBuilder.IsFrameworkGet("api/gateway").Should().BeFalse();

        var reviewed = ReadAllowlist.Load(Path.Combine(RepoRoot(), "tools", "CompatReplay", "read-allowlist.json"));
        reviewed.SafeGets.Single(s => s.Area == "data" && s.Template == "api/gateway").Reason
            .Should().Be("GraphQL over GET executes queries only; mutations over GET are refused by the server");
        var unresolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "data api/gateway" };
        CorpusBuilder.Mutates("GET", "data", "api/gateway", reviewed, unresolved).Should().BeFalse("reviewed safe");

        var unreviewed = ReadAllowlist.Parse("{}");
        CorpusBuilder.Mutates("GET", "data", "api/gateway", unreviewed, unresolved).Should().BeTrue("without the review it is just an unresolved GET");
    }

    [Fact]
    public void A_get_the_scan_could_not_resolve_is_mutating_unless_it_is_a_framework_endpoint_or_reviewed_safe()
    {
        var unresolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "os api/Mystery/Thing", "os api/Health/Check", "os api/swagger/index", "os api/Mystery/Reviewed" };
        var allow = ReadAllowlist.Parse("""{ "getReviewedSafe": [ { "area": "os", "template": "api/Mystery/Reviewed", "reason": "read by hand" } ] }""");

        CorpusBuilder.Mutates("GET", "os", "api/Mystery/Thing", allow, unresolved).Should().BeTrue();
        CorpusBuilder.Mutates("GET", "os", "api/Mystery/Thing", allow).Should().BeFalse("without an unresolved set the builder knows nothing");
        CorpusBuilder.Mutates("GET", "os", "api/Health/Check", allow, unresolved).Should().BeFalse("framework");
        CorpusBuilder.Mutates("GET", "os", "api/swagger/index", allow, unresolved).Should().BeFalse("framework");
        CorpusBuilder.Mutates("GET", "os", "api/Mystery/Reviewed", allow, unresolved).Should().BeFalse("reviewed safe");

        var built = CorpusBuilder.Build([Entry("os", "GET", "api/Mystery/Thing")], null, null, allow, unresolved).Requests;
        built.Where(r => r.Tags!.Contains("snapshot")).Should().OnlyContain(r => r.Mutates);
    }

    [Fact]
    public void Every_post_the_real_snapshot_classes_as_a_read_is_in_the_reviewed_list()
    {
        var allow = ReadAllowlist.Load(Path.Combine(RepoRoot(), "tools", "CompatReplay", "read-allowlist.json"));
        var snapshot = CorpusBuilder.LoadSnapshot(SnapshotDir);

        var postReads = snapshot.Where(e => e.Method == "POST" && !CorpusBuilder.Mutates(e.Method, e.Area, e.Template, allow)).ToList();

        postReads.Should().NotBeEmpty().And.OnlyContain(e => allow.Contains(e.Area, e.Method, e.Template));
        allow.Reads.Should().OnlyContain(r => !string.IsNullOrWhiteSpace(r.Review) && System.Text.RegularExpressions.Regex.IsMatch(r.Review!, @"\b\w+\.\w+"),
            "each reviewed read names the service method that was read (Class.Method)");
        allow.Reads.Should().OnlyContain(r => snapshot.Any(e => e.Area == r.Area && e.Method == r.Method && e.Template == r.Template),
            "a reviewed entry that is not in the snapshot is a typo");
        allow.Excluded.Should().NotBeEmpty().And.OnlyContain(x => !allow.Contains(x.Area, x.Method, x.Template) && !string.IsNullOrWhiteSpace(x.Reason));
    }

    [Fact]
    public void Known_writers_and_side_effect_gets_in_the_real_snapshot_are_mutating()
    {
        var allow = ReadAllowlist.Load(Path.Combine(RepoRoot(), "tools", "CompatReplay", "read-allowlist.json"));
        var snapshot = CorpusBuilder.LoadSnapshot(SnapshotDir);

        var mustMutate = snapshot.Where(e =>
            e.Template.Contains("PreSignedUrlForUpload", StringComparison.OrdinalIgnoreCase)
            || e.Template.Contains("pre-signed-url-for-upload", StringComparison.OrdinalIgnoreCase)
            || e.Template.Contains("Ping", StringComparison.OrdinalIgnoreCase) && e.Template.Contains("Health/Ping", StringComparison.OrdinalIgnoreCase)
            || e.Template.EndsWith("AccessToken", StringComparison.OrdinalIgnoreCase)
            || e.Template.Contains("download-zip", StringComparison.OrdinalIgnoreCase)).ToList();

        mustMutate.Should().HaveCountGreaterThan(6);
        mustMutate.Should().OnlyContain(e => CorpusBuilder.Mutates(e.Method, e.Area, e.Template, allow));
    }

    [Fact]
    public void Writes_get_a_json_body_from_the_fixtures_or_an_empty_object()
    {
        var fixtures = CorpusFixtures.Parse("""
            { "bodies": { "POST os api/Project/Create": { "name": "compat" } }, "mutates": { "POST os api/Project/Search": false } }
            """);
        var result = CorpusBuilder.Build(
            [Entry("os", "POST", "api/Project/Create"), Entry("os", "POST", "api/Other/Update"), Entry("os", "POST", "api/Project/Search")], fixtures, null, Reviewed);

        var create = result.Requests.Single(r => r.OldUrl == "/api/Project/Create");
        Encoding.UTF8.GetString(create.Body!).Should().Be("""{"name":"compat"}""");
        create.Headers["Content-Type"].Should().Be("application/json");
        Encoding.UTF8.GetString(result.Requests.Single(r => r.OldUrl == "/api/Other/Update").Body!).Should().Be("{}");
        result.Requests.Single(r => r.OldUrl == "/api/Project/Search").Mutates.Should().BeFalse("a fixtures override wins over the allow-list");
    }

    [Fact]
    public void Each_area_gets_an_unknown_path_a_wrong_verb_and_a_console_probe()
    {
        var requests = Build(Entry("os", "GET", "api/Things/List"), Entry("os", "GET", "api/Things/Other"), Entry("os", "POST", "api/Things/Other"));

        requests.Where(r => r.Tags?.Contains("unknown-path") == true && r.Area == "os").Should().ContainSingle()
            .Which.NewUrl.Should().StartWith("/api/os/compat-unknown");
        var wrong = requests.Single(r => r.Tags?.Contains("wrong-verb") == true);
        wrong.Method.Should().Be("PUT");
        wrong.OldUrl.Should().Be("/api/Things/List", "it picks the first read no area serves with PUT");
        wrong.Mutates.Should().BeFalse();
        requests.Single(r => r.Tags?.Contains("console") == true).Should().Match<ReplayRequest>(r => r.OldUrl == "/" && r.NewUrl == "/");
    }

    [Fact]
    public void Graph_log_history_and_the_log_service_lists_carry_the_tags_the_accepted_differences_need()
    {
        var requests = Build(Entry("data", "GET", "api/graph-log/history"), Entry("os", "GET", "api/Log/GetBlocksServices"), Entry("os", "GET", "api/Trace/GetBlocksServices"), Entry("os", "GET", "api/Other/Gets"));

        requests.Single(r => r.OldUrl == "/api/graph-log/history" && r.Tags!.Contains("snapshot")).Tags.Should().Contain("graph-log-history");
        requests.Where(r => r.OldUrl.EndsWith("GetBlocksServices", StringComparison.Ordinal) && r.Tags!.Contains("snapshot"))
            .Should().HaveCount(2).And.OnlyContain(r => r.Tags!.Contains("log-services"));
        requests.Single(r => r.OldUrl == "/api/Other/Gets" && r.Tags!.Contains("snapshot")).Tags.Should().NotContain("log-services");
    }

    [Fact]
    public void Api_endpoints_get_a_gateway_row_under_the_area_v4_prefix_and_host_level_paths_do_not()
    {
        var requests = Build(Entry("os", "GET", "api/Things/List"), Entry("data", "POST", "api/gateway"), Entry("os", "GET", "ping", true));

        var gateway = requests.Where(r => r.Tags!.Contains("entry:gateway")).ToList();
        gateway.Select(r => r.NewUrl).Should().BeEquivalentTo("/os/v4/Things/List", "/data/v4/gateway");
        gateway.Should().OnlyContain(r => r.OldUrl == r.NewUrl);
        gateway.Single(r => r.Area == "data").Mutates.Should().BeTrue();
    }

    [Fact]
    public void Non_os_endpoints_served_by_one_area_only_get_an_os_legacy_row_on_the_plain_api_path()
    {
        var requests = Build(
            Entry("logic", "GET", "api/Proxies/{proxyId}"),
            Entry("os", "GET", "api/Shared/List"), Entry("logic", "GET", "api/Shared/List"),
            Entry("localization", "GET", "api/Key/Gets"), Entry("logic", "GET", "api/Key/Gets"));

        var legacy = requests.Where(r => r.Tags!.Contains("entry:os-legacy")).ToList();

        legacy.Should().ContainSingle().Which.Should().Match<ReplayRequest>(r =>
            r.Area == "logic" && r.OldUrl.StartsWith("/api/Proxies/", StringComparison.Ordinal) && r.NewUrl == r.OldUrl);
    }

    [Fact]
    public void A_template_whose_first_segment_after_api_is_an_area_name_gets_no_os_legacy_row()
    {
        var requests = Build(
            Entry("monitor", "GET", "api/Monitor/ExportUptimeReport"), Entry("logic", "GET", "api/Data/Thing"),
            Entry("logic", "GET", "api/OS/Thing"), Entry("logic", "GET", "api/Proxies/List"));

        var legacy = requests.Where(r => r.Tags!.Contains("entry:os-legacy")).ToList();

        legacy.Should().ContainSingle().Which.OldUrl.Should().Be("/api/Proxies/List");
    }

    [Fact]
    public void Gateway_and_os_legacy_rows_keep_the_tags_the_accepted_differences_need()
    {
        var requests = Build(Entry("data", "GET", "api/graph-log/history"), Entry("logic", "GET", "api/Svc/GetBlocksServices"), Entry("os", "GET", "api/Log/GetBlocksServices"));

        requests.Where(r => r.Tags!.Contains("entry:gateway") && r.Area == "data").Should().OnlyContain(r => r.Tags!.Contains("graph-log-history"));
        requests.Where(r => r.Tags!.Contains("entry:gateway") && r.Area == "os").Should().OnlyContain(r => r.Tags!.Contains("log-services"));
        requests.Where(r => r.Tags!.Contains("entry:os-legacy") && r.Area == "data").Should().OnlyContain(r => r.Tags!.Contains("graph-log-history"));
    }

    [Fact]
    public void Host_tenant_rows_are_never_mutating_even_when_a_fixture_marks_the_read_as_a_write()
    {
        var fixtures = CorpusFixtures.Parse("""{ "mutates": { "GET os api/A/List": true } }""");

        var requests = CorpusBuilder.Build([Entry("os", "GET", "api/A/List"), Entry("os", "GET", "api/B/List")], fixtures, null, Reviewed).Requests;

        var rows = requests.Where(r => r.Tags!.Contains("entry:host-tenant")).ToList();
        rows.Should().ContainSingle().Which.OldUrl.Should().Be("/api/B/List");
        rows.Should().OnlyContain(r => !r.Mutates);
    }

    [Fact]
    public void The_wrong_verb_probe_skips_a_path_when_any_area_has_that_method_on_it()
    {
        var requests = Build(Entry("os", "GET", "api/A/Read"), Entry("data", "PUT", "api/A/Read"), Entry("os", "GET", "api/B/Read"));

        var wrong = requests.Where(r => r.Tags!.Contains("wrong-verb")).ToList();

        wrong.Should().ContainSingle(r => r.Area == "os").Which.OldUrl.Should().Be("/api/B/Read");
    }

    [Fact]
    public void Each_area_gets_one_host_resolved_tenant_row_without_a_tenant_key()
    {
        var requests = Build(Entry("os", "GET", "api/A/List"), Entry("os", "GET", "api/B/List"), Entry("data", "GET", "api/D/List"));

        var rows = requests.Where(r => r.Tags!.Contains("entry:host-tenant")).ToList();

        rows.Select(r => r.Area).Should().BeEquivalentTo("os", "data");
        rows.Should().OnlyContain(r => r.Tags!.Contains("no-tenant-key") && !r.Mutates && r.Method == "GET");
    }

    [Fact]
    public void The_shipped_auth_templates_load_hold_only_placeholders_and_name_real_endpoints()
    {
        var path = Path.Combine(RepoRoot(), "tools", "CompatReplay", "auth-templates.json");
        var rows = Corpus.Load(path);
        var snapshot = CorpusBuilder.LoadSnapshot(SnapshotDir);

        rows.SelectMany(r => r.Tags!).Should().Contain(["auth:host-cookie", "auth:origin-cookie", "auth:cookie-key", "auth:secret-hmac", "auth:cors-preflight"]);
        rows.SelectMany(r => r.Headers).Where(h => ReportWriter.IsSensitiveHeader(h.Key)).Should().OnlyContain(h => Corpus.IsPlaceholder(h.Value));
        rows.Where(r => r.Method != "OPTIONS").Should().OnlyContain(r => snapshot.Any(e => e.Area == r.Area && e.Method == r.Method
            && RouteTemplates.Match(e.Template, r.OldUrl.TrimStart('/')) != null));
        rows.Where(r => r.Tags!.Contains("auth:secret-hmac")).Should().OnlyContain(r => r.Mutates);
        rows.Where(r => r.Tags!.Contains("auth:host-cookie")).Should().OnlyContain(r => r.Tags!.Contains("no-bearer") && r.Tags!.Contains("no-tenant-key"));
    }

    [Fact]
    public void Usage_marks_the_rows_clients_call_and_reports_usage_without_a_row()
    {
        var usage = new[]
        {
            new UsageEntry("acme", "os", "GET", "api/Actions/Gets", 40),
            new UsageEntry("acme", "os", "GET", "api/Gone", 3),
        };

        var result = CorpusBuilder.Build([Entry("os", "GET", "api/Actions/Gets")], null, usage, Reviewed);

        result.Requests.Single(r => r.OldUrl == "/api/Actions/Gets" && r.Tags!.Contains("snapshot")).Tags.Should().Contain("client:acme");
        result.UnmatchedUsage.Should().ContainSingle().Which.Template.Should().Be("api/Gone");
    }

    [Fact]
    public void The_real_snapshot_builds_into_a_complete_resolved_corpus()
    {
        var snapshot = CorpusBuilder.LoadSnapshot(SnapshotDir);

        var requests = CorpusBuilder.Build(snapshot, null, null, ReadAllowlist.Load(Path.Combine(RepoRoot(), "tools", "CompatReplay", "read-allowlist.json"))).Requests;

        snapshot.Count.Should().BeGreaterThan(500);
        requests.Count(r => r.Tags?.Contains("snapshot") == true).Should().Be(snapshot.Count);
        requests.Should().OnlyContain(r => !r.OldUrl.Contains('{') && !r.NewUrl.Contains('{'));
        requests.Select(r => $"{r.Method} {r.Area} {r.NewUrl} {string.Join(",", r.Tags!.Where(t => t.StartsWith("entry:", StringComparison.Ordinal)))}").Should().OnlyHaveUniqueItems();
        requests.Select(r => r.Area).Distinct().Should().BeEquivalentTo("os", "data", "logic", "localization", "monitor");
        requests.Where(r => r.Tags?.Contains("snapshot") == true && r.Method is "DELETE" or "PUT" or "PATCH").Should().OnlyContain(r => r.Mutates);
    }
}
