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
        // os, data, localization, mailboxsync: icu-libs; logic, scheduler: icu-libs tzdata; monitor: icu-libs procps.
        { "deploy/Dockerfile.api", ["icu-libs", "tzdata", "wget", "ttf-liberation"] },
        { "deploy/Dockerfile.worker", ["icu-libs", "tzdata", "procps"] },
        // lmt-managedservice and lmt-archiverestore: icu-libs.
        { "deploy/Dockerfile.lmt-worker", ["icu-libs"] },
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
    public void Worker_image_build_fails_without_the_zone_database_and_publishes_the_Worker_host()
    {
        var dockerfile = Read("deploy/Dockerfile.worker");

        dockerfile.Should().Contain("dotnet publish server/src/Hosts/Workers/Worker/Worker.csproj");
        dockerfile.Should().Contain("ENTRYPOINT [\"dotnet\", \"Worker.dll\"]");
        dockerfile.Should().Contain("org.opencontainers.image.title=\"blocks-os-net-react-worker\"");
        dockerfile.Should().Contain("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false");
        dockerfile.Should().Contain("test -f /usr/share/zoneinfo/Asia/Dhaka");
        dockerfile.Should().Contain("test -f /usr/share/zoneinfo/Europe/Zurich");
    }

    [Fact]
    public void Lmt_worker_image_publishes_the_Lmt_Worker_host()
    {
        var dockerfile = Read("deploy/Dockerfile.lmt-worker");

        dockerfile.Should().Contain("dotnet publish server/src/Hosts/Workers/Lmt.Worker/Lmt.Worker.csproj");
        dockerfile.Should().Contain("ENTRYPOINT [\"dotnet\", \"Lmt.Worker.dll\"]");
        dockerfile.Should().Contain("org.opencontainers.image.title=\"blocks-os-net-react-lmt-worker\"");
        dockerfile.Should().Contain("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false");
    }

    [Fact]
    public void Images_json_ends_with_the_api_worker_and_lmt_worker_rows_only()
    {
        using var images = System.Text.Json.JsonDocument.Parse(Read(".github/images.json"));

        images.RootElement.EnumerateArray()
            .Select(e => (e.GetProperty("type").GetString(), e.GetProperty("dockerfile").GetString()))
            .Should().Equal(
                ("api", "deploy/Dockerfile.api"),
                ("worker", "deploy/Dockerfile.worker"),
                ("lmt-worker", "deploy/Dockerfile.lmt-worker"));
    }

    [Theory]
    [InlineData("ci-dev.yml")]
    [InlineData("ci-stg.yml")]
    [InlineData("ci_prod.yml")]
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
