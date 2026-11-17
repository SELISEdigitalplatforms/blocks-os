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
        CorpusBuilder.Build(entries, null, null).Requests;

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
        requests.Single(r => r.OldUrl.StartsWith("/api/Proxies/")).OldUrl.Should().MatchRegex("^/api/Proxies/[0-9a-f-]{36}$");
        requests.Single(r => r.OldUrl.StartsWith("/api/Things/")).OldUrl.Should().Be("/api/Things/1");
        requests.Single(r => r.OldUrl.StartsWith("/api/fn/")).OldUrl.Should().Contain("/api/fn/compat-fixture/");
    }

    [Theory]
    [InlineData("DELETE", "api/X/Remove", true)]
    [InlineData("PUT", "api/X/Put", true)]
    [InlineData("PATCH", "api/X/Patch", true)]
    [InlineData("POST", "api/X/Update", true)]
    [InlineData("POST", "api/X/Create", true)]
    [InlineData("POST", "api/X/GetOrCreate", true)]
    [InlineData("POST", "api/X/Unknownish", true)]
    [InlineData("POST", "api/X/GetList", false)]
    [InlineData("POST", "api/X/Gets", false)]
    [InlineData("POST", "api/X/GetLogsByDate", false)]
    [InlineData("POST", "api/X/Search", false)]
    [InlineData("GET", "api/X/Delete", false)]
    [InlineData("HEAD", "api/X/Anything", false)]
    public void Mutation_is_judged_by_verb_and_action_name_and_errs_towards_mutating(string method, string template, bool mutates)
    {
        var request = Build(Entry("os", method, template)).Single(r => r.Tags?.Contains("snapshot") == true);

        request.Mutates.Should().Be(mutates);
    }

    [Fact]
    public void Writes_get_a_json_body_from_the_fixtures_or_an_empty_object()
    {
        var fixtures = CorpusFixtures.Parse("""
            { "bodies": { "POST os api/Project/Create": { "name": "compat" } }, "mutates": { "POST os api/Project/Search": true } }
            """);
        var result = CorpusBuilder.Build(
            [Entry("os", "POST", "api/Project/Create"), Entry("os", "POST", "api/Other/Update"), Entry("os", "POST", "api/Project/Search")], fixtures, null);

        var create = result.Requests.Single(r => r.OldUrl == "/api/Project/Create");
        Encoding.UTF8.GetString(create.Body!).Should().Be("""{"name":"compat"}""");
        create.Headers["Content-Type"].Should().Be("application/json");
        Encoding.UTF8.GetString(result.Requests.Single(r => r.OldUrl == "/api/Other/Update").Body!).Should().Be("{}");
        result.Requests.Single(r => r.OldUrl == "/api/Project/Search").Mutates.Should().BeTrue("a fixtures override wins over the name rule");
    }

    [Fact]
    public void Each_area_gets_an_unknown_path_a_wrong_verb_and_a_console_probe()
    {
        var requests = Build(Entry("os", "GET", "api/Things/List"), Entry("os", "GET", "api/Things/Other"), Entry("os", "POST", "api/Things/Other"));

        requests.Where(r => r.Tags?.Contains("unknown-path") == true).Should().ContainSingle()
            .Which.NewUrl.Should().StartWith("/api/os/compat-unknown");
        var wrong = requests.Single(r => r.Tags?.Contains("wrong-verb") == true);
        wrong.Method.Should().Be("PUT");
        wrong.OldUrl.Should().Be("/api/Things/List", "it picks a read whose path has no other verb");
        wrong.Mutates.Should().BeFalse();
        requests.Single(r => r.Tags?.Contains("console") == true).Should().Match<ReplayRequest>(r => r.OldUrl == "/" && r.NewUrl == "/");
    }

    [Fact]
    public void Usage_marks_the_rows_clients_call_and_reports_usage_without_a_row()
    {
        var usage = new[]
        {
            new UsageEntry("acme", "os", "GET", "api/Actions/Gets", 40),
            new UsageEntry("acme", "os", "GET", "api/Gone", 3),
        };

        var result = CorpusBuilder.Build([Entry("os", "GET", "api/Actions/Gets")], null, usage);

        result.Requests.Single(r => r.OldUrl == "/api/Actions/Gets" && r.Tags!.Contains("snapshot")).Tags.Should().Contain("client:acme");
        result.UnmatchedUsage.Should().ContainSingle().Which.Template.Should().Be("api/Gone");
    }

    [Fact]
    public void The_real_snapshot_builds_into_a_complete_resolved_corpus()
    {
        var snapshot = CorpusBuilder.LoadSnapshot(SnapshotDir);

        var requests = CorpusBuilder.Build(snapshot, null, null).Requests;

        snapshot.Count.Should().BeGreaterThan(500);
        requests.Count(r => r.Tags?.Contains("snapshot") == true).Should().Be(snapshot.Count);
        requests.Should().OnlyContain(r => !r.OldUrl.Contains('{') && !r.NewUrl.Contains('{'));
        requests.Select(r => $"{r.Method} {r.Area} {r.NewUrl}").Should().OnlyHaveUniqueItems();
        requests.Select(r => r.Area).Distinct().Should().BeEquivalentTo("os", "data", "logic", "localization", "monitor");
        requests.Where(r => r.Tags?.Contains("snapshot") == true && r.Method is "DELETE" or "PUT" or "PATCH").Should().OnlyContain(r => r.Mutates);
    }
}
