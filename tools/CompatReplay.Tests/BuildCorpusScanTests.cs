using System.Text.Json;
using CompatReplay;
using FluentAssertions;

namespace CompatReplay.Tests;

/// <summary>
/// build-corpus is deny-by-default: it runs the write scan over --source-root and refuses to write a corpus while a flagged
/// or unresolved GET is on neither list. Without --source-root it refuses, unless --skip-scan marks every GET that is not
/// reviewed safe as mutating.
/// </summary>
public sealed class BuildCorpusScanTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("compat-build-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private const string ThingsController = """
        namespace Fake;

        [Route("api/[controller]")]
        public class ThingsController : ControllerBase
        {
            [HttpGet("Get")]
            public async Task<IActionResult> Get()
            {
                await _repository.InsertAsync(new Thing());
                return Ok();
            }

            [HttpGet("Peek")]
            public IActionResult Peek()
            {
                return Ok();
            }
        }
        """;

    private static string Source(string file, string cls) => $"blocks-os/server/Api/Controllers/{file}.cs ({cls})";

    private (string Snapshot, string Root, string Out) Setup(params (string Method, string Template, string Source)[] entries)
    {
        var snapshot = Directory.CreateDirectory(Path.Combine(_dir, "snapshot")).FullName;
        var json = string.Join(",", entries.Select(e => $$"""{ "area": "os", "method": "{{e.Method}}", "template": "{{e.Template}}", "anonymous": false, "source": "{{e.Source}}" }"""));
        File.WriteAllText(Path.Combine(snapshot, "os.json"), "[" + json + "]");
        var controllers = Directory.CreateDirectory(Path.Combine(_dir, "root", "server", "src", "Hosts", "Api", "Controllers", "Os")).FullName;
        File.WriteAllText(Path.Combine(controllers, "ThingsController.cs"), ThingsController);
        return (snapshot, Path.Combine(_dir, "root"), Path.Combine(_dir, "corpus.json"));
    }

    private static async Task<(int Exit, string Out, string Err)> Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await Cli.RunAsync(["build-corpus", .. args], _ => null, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static ReplayRequest Snapshot(string corpus, string url) =>
        Corpus.Load(corpus).Single(r => r.Method == "GET" && r.OldUrl == url && r.Tags!.Contains("snapshot"));

    [Fact]
    public async Task Without_source_root_or_skip_scan_it_refuses()
    {
        var (snapshot, _, output) = Setup(("GET", "api/Things/Peek", Source("ThingsController", "ThingsController")));

        var (exit, _, err) = await Run("--snapshot", snapshot, "--out", output);

        exit.Should().Be(2);
        err.Should().Contain("--source-root").And.Contain("--skip-scan");
        File.Exists(output).Should().BeFalse();
    }

    [Fact]
    public async Task A_flagged_get_on_neither_list_makes_it_refuse_and_list_the_get()
    {
        var (snapshot, root, output) = Setup(
            ("GET", "api/Things/Get", Source("ThingsController", "ThingsController")),
            ("GET", "api/Things/Peek", Source("ThingsController", "ThingsController")));

        var (exit, _, err) = await Run("--snapshot", snapshot, "--source-root", root, "--out", output);

        exit.Should().Be(2);
        err.Should().Contain("os api/Things/Get").And.Contain("InsertAsync");
        err.Should().NotContain("os api/Things/Peek");
        File.Exists(output).Should().BeFalse();
    }

    [Fact]
    public async Task An_unresolved_get_on_neither_list_makes_it_refuse()
    {
        var (snapshot, root, output) = Setup(
            ("GET", "api/Mystery/Thing", Source("MysteryController", "MysteryController")),
            ("GET", "api/Things/Peek", Source("ThingsController", "ThingsController")));

        var (exit, _, err) = await Run("--snapshot", snapshot, "--source-root", root, "--out", output);

        exit.Should().Be(2);
        err.Should().Contain("os api/Mystery/Thing").And.Contain("unresolved");
        File.Exists(output).Should().BeFalse();
    }

    [Fact]
    public async Task Clean_gets_write_the_corpus_and_a_framework_or_denied_unresolved_get_does_not_refuse()
    {
        var (snapshot, root, output) = Setup(
            ("GET", "api/Things/Peek", Source("ThingsController", "ThingsController")),
            ("GET", "swagger", "framework"),
            ("GET", "api/Integration/GetRequest", Source("MissingController", "MissingController")));

        var (exit, stdout, err) = await Run("--snapshot", snapshot, "--source-root", root, "--out", output);

        exit.Should().Be(0, err);
        stdout.Should().Contain("Wrote");
        Snapshot(output, "/api/Things/Peek").Mutates.Should().BeFalse();
        Snapshot(output, "/swagger").Mutates.Should().BeFalse("framework endpoints are exempt");
        Snapshot(output, "/api/Integration/GetRequest").Mutates.Should().BeTrue("denied by hand");
    }

    [Fact]
    public async Task A_reviewed_safe_unresolved_get_is_a_read_and_the_signalr_hub_is_mutating()
    {
        var (snapshot, root, output) = Setup(
            ("GET", "api/gateway", Source("GatewayController", "GatewayController")),
            ("GET", "api/notificationHub", "blocks-logic/server/Api/Program.cs: MapHub"));
        var json = File.ReadAllText(Path.Combine(snapshot, "os.json")).Replace("\"area\": \"os\"", "\"area\": \"data\"", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(snapshot, "os.json"), json);

        var (exit, _, err) = await Run("--snapshot", snapshot, "--source-root", root, "--out", output);

        exit.Should().Be(0, err);
        Snapshot(output, "/api/gateway").Mutates.Should().BeFalse("GraphQL over GET is reviewed safe");
        Snapshot(output, "/api/notificationHub").Mutates.Should().BeTrue("SignalR is checked by hand");
    }

    [Fact]
    public async Task A_source_root_that_does_not_exist_is_a_usage_error()
    {
        var (snapshot, _, output) = Setup(("GET", "api/Things/Peek", Source("ThingsController", "ThingsController")));

        var (exit, _, err) = await Run("--snapshot", snapshot, "--source-root", Path.Combine(_dir, "nope"), "--out", output);

        exit.Should().Be(2);
        err.Should().Contain("--source-root");
    }

    [Fact]
    public async Task Skip_scan_warns_and_marks_every_get_that_is_not_reviewed_safe_as_mutating()
    {
        var (snapshot, _, output) = Setup(
            ("GET", "api/Things/Peek", Source("ThingsController", "ThingsController")),
            ("GET", "swagger", "framework"));
        // A reviewed-safe GET stays a read: data api/gateway is on the list.
        File.WriteAllText(Path.Combine(snapshot, "data.json"),
            """[{ "area": "data", "method": "GET", "template": "api/gateway", "anonymous": true, "source": "x" }]""");

        var (exit, _, err) = await Run("--snapshot", snapshot, "--skip-scan", "--out", output);

        exit.Should().Be(0, err);
        err.Should().Contain("WARNING").And.Contain("--skip-scan");
        Snapshot(output, "/api/Things/Peek").Mutates.Should().BeTrue();
        Snapshot(output, "/swagger").Mutates.Should().BeTrue("with the scan skipped even framework GETs are not assumed to be reads");
        Snapshot(output, "/api/gateway").Mutates.Should().BeFalse("reviewed safe");
    }

    [Fact]
    public async Task Skip_scan_does_not_need_a_source_root_and_a_source_root_wins_over_nothing_else()
    {
        var (snapshot, root, output) = Setup(("GET", "api/Things/Peek", Source("ThingsController", "ThingsController")));

        var (exit, _, err) = await Run("--snapshot", snapshot, "--source-root", root, "--skip-scan", "--out", output);

        exit.Should().Be(0, err);
        err.Should().Contain("WARNING");
        Snapshot(output, "/api/Things/Peek").Mutates.Should().BeTrue("--skip-scan wins: the scan did not run");
    }

    [Fact]
    public async Task The_real_snapshot_builds_with_the_real_source_and_denies_the_signalr_hub()
    {
        var output = Path.Combine(_dir, "real.json");

        var (exit, _, err) = await Run("--snapshot", CorpusBuilderTests.SnapshotDir, "--source-root", CorpusBuilderTests.RepoRoot(), "--out", output);

        exit.Should().Be(0, err);
        var corpus = Corpus.Load(output);
        corpus.Where(r => r.OldUrl == "/api/notificationHub" && r.Method == "GET").Should().OnlyContain(r => r.Mutates);
        corpus.Single(r => r.Area == "data" && r.OldUrl == "/api/gateway" && r.Method == "GET" && r.Tags!.Contains("snapshot")).Mutates.Should().BeFalse();
        corpus.Single(r => r.Area == "os" && r.OldUrl == "/api/Integration/GetRequest" && r.Tags!.Contains("snapshot")).Mutates.Should().BeTrue();
        JsonSerializer.Serialize(corpus).Should().NotBeEmpty();
    }
}
