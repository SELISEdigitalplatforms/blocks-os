using System.Xml.Linq;
using FluentAssertions;

namespace Drivers.Tests;

/// <summary>
/// The Storage code of this repo is the project <c>Storage.DomainService</c> (shipped in <c>Driver.OS</c>). A project in
/// <c>server/src</c> that still referenced the <c>SeliseBlocks.StorageDriver.OS</c> package would load a second copy of the
/// same types.
/// </summary>
public class NoStorageDriverPackageTests
{
    [Fact]
    public void No_project_under_src_references_the_StorageDriver_OS_package()
    {
        var src = Path.Combine(ServerRoot(), "src");

        var offenders = Directory.GetFiles(src, "*.csproj", SearchOption.AllDirectories)
            .Where(f => XDocument.Load(f).Descendants()
                .Where(e => e.Name.LocalName is "PackageReference" or "PackageVersion")
                .Any(e => string.Equals((string?)e.Attribute("Include"), "SeliseBlocks.StorageDriver.OS", StringComparison.OrdinalIgnoreCase)))
            .Select(f => Path.GetRelativePath(src, f))
            .ToList();

        offenders.Should().BeEmpty();
    }

    [Fact]
    public void The_central_package_list_no_longer_pins_StorageDriver_OS()
    {
        File.ReadAllText(Path.Combine(ServerRoot(), "Directory.Packages.props"))
            .Should().NotContain("SeliseBlocks.StorageDriver.OS");
    }

    private static string ServerRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Blocks.slnx")))
                return dir.FullName;
        }

        throw new InvalidOperationException("Blocks.slnx not found above " + AppContext.BaseDirectory);
    }
}
