using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace Workers.Tests.Deploy;

/// <summary>
/// The values files under <c>deploy/gitops</c> set the environment the host reads its <c>appsettings.&lt;env&gt;.json</c>
/// by. The images default to <c>Production</c>, and no <c>appsettings.Production.json</c> exists: without the setting
/// the Api would start on <c>appsettings.json</c> alone (no <c>FrontendRuntime</c>, IAM domains, root tenant, per-area
/// URLs). Both names are set: the Api (WebApplication, Genesis) reads <c>ASPNETCORE_ENVIRONMENT</c>, the workers' generic
/// host reads <c>DOTNET_ENVIRONMENT</c>. Each worker also gets a termination grace period longer than its host's
/// shutdown timeout, so in-flight work finishes before the pod is killed.
/// </summary>
public sealed partial class ValuesFileTests
{
    private static readonly string[] Clusters = ["aks-blocks-dev", "aks-blocks-stg", "aks-blocks-prod"];

    /// <summary>Image type → host project folder under <c>server/src/Hosts</c>.</summary>
    private static readonly Dictionary<string, string> Hosts = new()
    {
        ["api"] = "Api",
        ["os-worker"] = "Workers/Os.Worker",
        ["lmt-managedservice-worker"] = "Workers/Lmt.ManagedService.Worker",
        ["lmt-archiverestore-worker"] = "Workers/Lmt.ArchiveRestore.Worker",
        ["localization-worker"] = "Workers/Localization.Worker",
        ["monitor-worker"] = "Workers/Monitor.Worker",
        ["data-worker"] = "Workers/Data.Worker",
        ["logic-worker"] = "Workers/Logic.Worker",
        ["scheduler-worker"] = "Workers/Scheduler.Worker",
        ["mailboxsync-worker"] = "Workers/MailBoxSync.Worker",
    };

    /// <summary>
    /// Hosts that keep per-environment files but none for this environment, as the old service ("type env: reason").
    /// </summary>
    private static readonly Dictionary<string, string> NoFileForEnvironment = new()
    {
        ["data-worker prod"] = "the old data worker (and data Api) had appsettings.dev.json and appsettings.stg.json only; prod reads appsettings.json and the secret document, as before",
    };

    public static TheoryData<string, string> ValuesFiles()
    {
        var data = new TheoryData<string, string>();
        using var images = JsonDocument.Parse(DeployImageTests.Read(".github/images.json"));
        foreach (var type in images.RootElement.EnumerateArray().Select(e => e.GetProperty("type").GetString()!))
        {
            foreach (var cluster in Clusters)
            {
                data.Add(cluster, type);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ValuesFiles))]
    public void Every_values_file_sets_the_environment_of_its_cluster(string cluster, string type)
    {
        var values = DeployImageTests.Read($"deploy/gitops/{cluster}/blocks-os-net-react-{type}.values.yaml");
        var environment = cluster["aks-blocks-".Length..];

        EnvValue(values, "ASPNETCORE_ENVIRONMENT").Should().Be(environment);
        EnvValue(values, "DOTNET_ENVIRONMENT").Should().Be(environment);
    }

    [Theory]
    [MemberData(nameof(ValuesFiles))]
    public void The_host_has_the_appsettings_file_of_that_environment(string cluster, string type)
    {
        Hosts.Should().ContainKey(type, "every image in .github/images.json maps to its host project");
        var environment = cluster["aks-blocks-".Length..];
        var host = Path.Combine(DeployImageTests.RepoRootPath(), "server", "src", "Hosts", Hosts[type]);
        var perEnvironment = Clusters.Select(c => c["aks-blocks-".Length..])
            .Where(e => File.Exists(Path.Combine(host, $"appsettings.{e}.json"))).ToList();

        if (perEnvironment.Count == 0)
        {
            return; // only appsettings.json (and Development): every environment reads the same files, as the old service
        }

        if (NoFileForEnvironment.ContainsKey($"{type} {environment}"))
        {
            perEnvironment.Should().NotContain(environment, "the exception list must stay accurate");
            return;
        }

        perEnvironment.Should().Contain(environment, $"{Hosts[type]} keeps per-environment files, so appsettings.{environment}.json must exist");
    }

    [Theory]
    [MemberData(nameof(ValuesFiles))]
    public void Every_worker_has_a_grace_period_longer_than_its_shutdown_timeout(string cluster, string type)
    {
        var values = DeployImageTests.Read($"deploy/gitops/{cluster}/blocks-os-net-react-{type}.values.yaml");
        if (type == "api")
        {
            return;
        }

        var match = Grace().Match(values);
        match.Success.Should().BeTrue($"{type} sets terminationGracePeriodSeconds");
        var seconds = int.Parse(match.Groups["seconds"].Value, System.Globalization.CultureInfo.InvariantCulture);

        // Scheduler: Hangfire waits 45 s for a running fire and the host 60 s (SchedulerHangfireStorage.ShutdownTimeout
        // plus 15 s). Other workers: the generic host's default 30 s shutdown timeout.
        seconds.Should().BeGreaterThanOrEqualTo(type == "scheduler-worker" ? 75 : 45);
    }

    private static string? EnvValue(string values, string name)
    {
        var match = Regex.Match(values, $@"(?m)^\s*-\s*name:\s*{name}\s*\r?\n\s*value:\s*""?(?<value>[^""\r\n]+)""?\s*$");
        return match.Success ? match.Groups["value"].Value.Trim() : null;
    }

    [GeneratedRegex(@"(?m)^terminationGracePeriodSeconds:\s*(?<seconds>\d+)")]
    private static partial Regex Grace();
}
