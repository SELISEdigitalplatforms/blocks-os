using System.Xml.Linq;
using FluentAssertions;

namespace Drivers.Tests;

/// <summary>One version per NuGet package (Global Constraints, design §6.4): the central file pins each package once.</summary>
public class CentralPackageVersionTests
{
    [Fact]
    public void Central_file_pins_a_package_once()
    {
        var file = Path.Combine("server", "Directory.Packages.props");
        PackageVersions(Path.Combine(RepoRoot(), file))
            .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .Should().BeEmpty("{0} pins each package once", file);
    }

    private static IEnumerable<(string Id, string Version)> PackageVersions(string file) =>
        XDocument.Load(file).Descendants()
            .Where(e => e.Name.LocalName == "PackageVersion")
            .Select(e => ((string)e.Attribute("Include")!, (string)e.Attribute("Version")!));

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "server", "Blocks.slnx")))
                return dir.FullName;
        }

        throw new InvalidOperationException("repository root (server/Blocks.slnx) not found above " + AppContext.BaseDirectory);
    }
}
