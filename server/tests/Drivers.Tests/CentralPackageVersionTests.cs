using System.Xml.Linq;
using FluentAssertions;

namespace Drivers.Tests;

/// <summary>
/// One version per NuGet package (Global Constraints, design §6.4). The sandbox (logic's FunctionRunner) keeps its own
/// <c>sandbox/src/Directory.Packages.props</c> (transitive pinning on, stricter analyzers), so the two central files are
/// checked against each other: every package both pin has the same version.
/// </summary>
public class CentralPackageVersionTests
{
    [Fact]
    public void Sandbox_pins_every_shared_package_at_the_server_version()
    {
        var server = Pins(Path.Combine(RepoRoot(), "server", "Directory.Packages.props"));
        var sandbox = Pins(Path.Combine(RepoRoot(), "sandbox", "src", "Directory.Packages.props"));

        sandbox.Where(p => server.TryGetValue(p.Key, out var version) && version != p.Value)
            .Select(p => $"{p.Key}: sandbox {p.Value}, server {server[p.Key]}")
            .Should().BeEmpty("a package pinned in both central files has one version");
    }

    [Fact]
    public void Each_central_file_pins_a_package_once()
    {
        foreach (var file in new[] { Path.Combine("server", "Directory.Packages.props"), Path.Combine("sandbox", "src", "Directory.Packages.props") })
        {
            PackageVersions(Path.Combine(RepoRoot(), file))
                .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .Should().BeEmpty("{0} pins each package once", file);
        }
    }

    private static Dictionary<string, string> Pins(string file) =>
        PackageVersions(file).ToDictionary(p => p.Id, p => p.Version, StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<(string Id, string Version)> PackageVersions(string file) =>
        XDocument.Load(file).Descendants()
            .Where(e => e.Name.LocalName == "PackageVersion")
            .Select(e => ((string)e.Attribute("Include")!, (string)e.Attribute("Version")!));

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "server", "Blocks.slnx")) && Directory.Exists(Path.Combine(dir.FullName, "sandbox")))
                return dir.FullName;
        }

        throw new InvalidOperationException("repository root (server/Blocks.slnx and sandbox/) not found above " + AppContext.BaseDirectory);
    }
}
