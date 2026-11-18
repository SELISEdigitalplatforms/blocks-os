using System.Text.Json;
using FluentAssertions;
using YamlDotNet.RepresentationModel;

namespace Workers.Tests.Deploy;

/// <summary>
/// A job that calls a reusable workflow hands its <c>GITHUB_TOKEN</c> permissions down, and GitHub rejects the run before
/// any step when a called job asks for more (<c>id-token: write</c> for the image push, <c>contents: write</c> for the
/// values update). Each calling job must grant exactly what the called workflow declares at its pinned ref: no less (the
/// run fails), no more (least privilege). The declared needs are a committed snapshot
/// (<c>.github/called-workflow-permissions.json</c>, read with <c>.github/scripts/called-workflow-permissions.sh</c>), so the test
/// needs no network; a new or changed pin without a snapshot entry fails it.
/// </summary>
public sealed class CalledWorkflowPermissionsTests
{
    private static readonly string[] Levels = ["none", "read", "write"];

    public static TheoryData<string, string> CallingJobs()
    {
        var data = new TheoryData<string, string>();
        foreach (var file in Directory.GetFiles(Path.Combine(DeployImageTests.RepoRootPath(), ".github", "workflows"), "*.yml").Order())
        {
            foreach (var (job, _) in Jobs(Load(file)).Where(j => Uses(j.Job) is { } uses && uses.Contains("/.github/workflows/", StringComparison.Ordinal)))
            {
                data.Add(Path.GetFileName(file), job);
            }
        }

        return data;
    }

    [Fact]
    public void The_ci_workflows_call_reusable_workflows()
    {
        CallingJobs().Should().HaveCountGreaterThanOrEqualTo(6, "build and update-gitops in ci-dev, ci-stg and ci_prod");
    }

    [Theory]
    [MemberData(nameof(CallingJobs))]
    public void A_calling_job_grants_exactly_what_the_called_workflow_declares(string workflow, string jobName)
    {
        var root = Load(Path.Combine(DeployImageTests.RepoRootPath(), ".github", "workflows", workflow));
        var job = Jobs(root).Single(j => j.Name == jobName).Job;
        var uses = Uses(job)!;
        var snapshot = Snapshot();
        snapshot.Should().ContainKey(uses, "the called workflow's permissions at this ref are in .github/called-workflow-permissions.json");

        // What the called workflow's jobs ask for, as one set: the highest level per scope.
        var needed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var scopes in snapshot[uses].Values)
        {
            foreach (var (scope, level) in scopes)
            {
                needed[scope] = Max(needed.GetValueOrDefault(scope, "none"), level);
            }
        }

        // The token the job hands down: its own block, else the workflow's top-level block.
        var granted = Permissions(job) ?? Permissions(root)
            ?? throw new InvalidOperationException($"{workflow}: neither job {jobName} nor the workflow sets permissions (the organization default applies)");

        granted.Where(g => g.Value != "none").Should().BeEquivalentTo(needed.Where(n => n.Value != "none"),
            $"{workflow} job {jobName} calls {uses}");
    }

    private static string Max(string a, string b) => Array.IndexOf(Levels, a) >= Array.IndexOf(Levels, b) ? a : b;

    private static Dictionary<string, Dictionary<string, Dictionary<string, string>>> Snapshot()
    {
        using var document = JsonDocument.Parse(DeployImageTests.Read(".github/called-workflow-permissions.json"));
        return document.RootElement.EnumerateObject().Where(p => !p.Name.StartsWith('_')).ToDictionary(
            p => p.Name,
            p => p.Value.EnumerateObject().ToDictionary(
                j => j.Name,
                j => j.Value.EnumerateObject().ToDictionary(s => s.Name, s => s.Value.GetString()!)));
    }

    private static YamlMappingNode Load(string path)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(File.ReadAllText(path)));
        return (YamlMappingNode)stream.Documents[0].RootNode;
    }

    private static IEnumerable<(string Name, YamlMappingNode Job)> Jobs(YamlMappingNode root) =>
        root.Children.TryGetValue(new YamlScalarNode("jobs"), out var jobs) && jobs is YamlMappingNode map
            ? map.Children.Select(c => (((YamlScalarNode)c.Key).Value!, (YamlMappingNode)c.Value))
            : [];

    private static string? Uses(YamlMappingNode job) =>
        job.Children.TryGetValue(new YamlScalarNode("uses"), out var uses) ? ((YamlScalarNode)uses).Value : null;

    /// <summary>A <c>permissions:</c> block as scope → level; <c>read-all</c>/<c>write-all</c> are not used here.</summary>
    private static Dictionary<string, string>? Permissions(YamlMappingNode node)
    {
        if (!node.Children.TryGetValue(new YamlScalarNode("permissions"), out var value))
        {
            return null;
        }

        return value is YamlMappingNode map
            ? map.Children.ToDictionary(c => ((YamlScalarNode)c.Key).Value!, c => ((YamlScalarNode)c.Value).Value!)
            : throw new InvalidOperationException($"permissions: {value} is not a scope list");
    }
}
