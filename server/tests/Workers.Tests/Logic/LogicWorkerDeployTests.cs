using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace Workers.Tests.LogicHost;

/// <summary>
/// Deploy files of Logic.Worker: its own Dockerfile (with tzdata, since workflow schedule and date nodes resolve IANA
/// time zones, as the old logic worker image did), an images.json row, and a values file per cluster at 0 replicas.
/// </summary>
public partial class LogicWorkerDeployTests
{
    private const string Type = "logic-worker";
    private const string Dockerfile = "deploy/Dockerfile.logic-worker";

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, ".github", "images.json")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("The repo root (.github/images.json) was not found above " + AppContext.BaseDirectory);
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(RepoRoot(), relative));

    [Fact]
    public void Images_json_has_one_logic_worker_row_pointing_at_its_Dockerfile()
    {
        using var images = JsonDocument.Parse(Read(".github/images.json"));

        images.RootElement.EnumerateArray()
            .Where(e => e.GetProperty("type").GetString() == Type)
            .Select(e => e.GetProperty("dockerfile").GetString())
            .Should().Equal(Dockerfile);
    }

    [Fact]
    public void Dockerfile_publishes_Logic_Worker_and_installs_tzdata_and_icu()
    {
        var dockerfile = Read(Dockerfile);

        dockerfile.Should().Contain("dotnet publish server/src/Hosts/Workers/Logic.Worker/Logic.Worker.csproj");
        dockerfile.Should().Contain("ENTRYPOINT [\"dotnet\", \"Logic.Worker.dll\"]");
        dockerfile.Should().Contain("org.opencontainers.image.title=\"blocks-os-net-react-logic-worker\"");
        dockerfile.Should().Contain("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false");
        ApkAdd().Matches(dockerfile).SelectMany(m => m.Groups["packages"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Should().Contain(["icu-libs", "tzdata"]);
        // The build fails if the zone database is missing from the image.
        dockerfile.Should().Contain("test -f /usr/share/zoneinfo/Asia/Dhaka");
    }

    [Theory]
    [InlineData("aks-blocks-dev")]
    [InlineData("aks-blocks-stg")]
    [InlineData("aks-blocks-prod")]
    public void Values_file_per_cluster_keeps_the_worker_at_0_replicas_without_service_or_ingress(string cluster)
    {
        var values = Read($"deploy/gitops/{cluster}/blocks-os-net-react-{Type}.values.yaml");

        Replicas().Match(values).Groups["count"].Value.Should().Be("0");
        values.Should().Contain("service:\n  enabled: false");
        values.Should().Contain("ingress:\n  enabled: false");
        values.Should().Contain($"repository: {cluster["aks-blocks-".Length..]}-blocks-os-net-react-{Type}");
    }

    [Fact]
    public void Gitops_readme_lists_the_three_values_files()
    {
        var readme = Read("deploy/gitops/README.md");

        foreach (var cluster in new[] { "aks-blocks-dev", "aks-blocks-stg", "aks-blocks-prod" })
        {
            readme.Should().Contain($"| {cluster} | blocks-os-net-react-{Type}.values.yaml | 0 |");
        }
    }

    [GeneratedRegex(@"apk add --no-cache (?<packages>[^\r\n]+)")]
    private static partial Regex ApkAdd();

    [GeneratedRegex(@"(?m)^replicaCount:\s*(?<count>\d+)")]
    private static partial Regex Replicas();
}
