using System.Text.RegularExpressions;
using FluentAssertions;

namespace Workers.Tests.Deploy;

/// <summary>
/// The runtime packages of every new image cover what the old images it replaces installed (the old Dockerfiles at
/// the cut-off, 001db596 <c>import/blocks-*/Dockerfile*</c>). A package an old image had and the new one lacks is a
/// runtime regression: the monitor uptime report PDF needs a TrueType face (<c>ttf-liberation</c>), for example, and
/// threw on every call without it.
/// </summary>
public sealed partial class DeployImageTests
{
    /// <summary>New Dockerfile → the union of <c>apk add</c> packages of the old images it replaces.</summary>
    public static TheoryData<string, string[]> OldImagePackages => new()
    {
        // os, data, localization: icu-libs; logic: icu-libs tzdata; monitor: icu-libs wget ttf-liberation tzdata.
        { "deploy/Dockerfile.api", ["icu-libs", "tzdata", "wget", "ttf-liberation"] },
        { "deploy/Dockerfile.os-worker", ["icu-libs"] },
        { "deploy/Dockerfile.lmt-managedservice-worker", ["icu-libs"] },
        { "deploy/Dockerfile.lmt-archiverestore-worker", ["icu-libs"] },
        { "deploy/Dockerfile.data-worker", ["icu-libs"] },
        { "deploy/Dockerfile.localization-worker", ["icu-libs"] },
        { "deploy/Dockerfile.logic-worker", ["icu-libs", "tzdata"] },
        { "deploy/Dockerfile.scheduler-worker", ["icu-libs", "tzdata"] },
        { "deploy/Dockerfile.mailboxsync-worker", ["icu-libs"] },
        // The old monitor worker installed procps (its health check runs pgrep).
        { "deploy/Dockerfile.monitor-worker", ["icu-libs", "procps"] },
    };

    [Theory]
    [MemberData(nameof(OldImagePackages))]
    public void Every_runtime_package_of_the_old_images_is_installed(string dockerfile, string[] oldPackages)
    {
        var installed = ApkAdd().Matches(Read(dockerfile))
            .SelectMany(m => m.Groups["packages"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToList();

        installed.Should().Contain(oldPackages, $"{dockerfile} replaces old images that installed them");
    }

    [Fact]
    public void The_Api_image_build_fails_without_the_font_the_uptime_report_needs()
    {
        var dockerfile = Read("deploy/Dockerfile.api");

        // ReportFontResolver searches /usr/share/fonts (recursively) for LiberationSans-Regular.ttf first; the build
        // step fails when the face is not there, so an image without it is never produced.
        dockerfile.Should().MatchRegex(@"find /usr/share/fonts [^\n]*-name LiberationSans-Regular\.ttf[^\n]*\| grep -q \.");
        dockerfile.Should().Contain("test -f /usr/share/zoneinfo/Asia/Dhaka");
    }

    [Fact]
    public void The_Api_image_build_has_the_old_ingress_table_the_Api_embeds()
    {
        // Api.csproj embeds tools/alias-table/examples/*.yaml (OldHostIngressTable); the build context must carry it.
        Read("deploy/Dockerfile.api").Should().Contain("COPY tools/alias-table/examples ./tools/alias-table/examples");
        Read(".dockerignore").Should().NotContain("tools");
    }

    [Fact]
    public void The_replicas_workflow_checks_the_font_inside_the_built_Api_image()
    {
        var workflow = Read(".github/workflows/replicas-e2e.yml");

        workflow.Should().Contain("blocks-os-net-react-api:replicas -c 'find /usr/share/fonts -name LiberationSans-Regular.ttf | grep -q .'");
    }

    [Theory]
    [InlineData("ci-dev.yml")]
    [InlineData("ci-stg.yml")]
    [InlineData("ci_prod.yml")]
    [InlineData("replicas-e2e.yml")]
    public void Every_workflow_limits_the_token_to_reading_the_repository(string workflow)
    {
        // Top level, so every job (and every called workflow) gets at most contents: read unless a job widens it.
        Read(".github/workflows/" + workflow).Should().MatchRegex(@"(?m)^permissions:\r?\n  contents: read\r?\n");
    }

    internal static string RepoRootPath() => RepoRoot();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, ".github", "images.json")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("The repo root (.github/images.json) was not found above " + AppContext.BaseDirectory);
    }

    internal static string Read(string relative) => File.ReadAllText(Path.Combine(RepoRoot(), relative));

    [GeneratedRegex(@"apk add --no-cache (?<packages>[^\r\n&\\]+)")]
    private static partial Regex ApkAdd();
}
