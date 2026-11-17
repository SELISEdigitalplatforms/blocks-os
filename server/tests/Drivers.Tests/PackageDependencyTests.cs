using System.Diagnostics;
using System.IO.Compression;
using System.Xml.Linq;
using FluentAssertions;

namespace Drivers.Tests;

/// <summary>
/// What a consumer gets from the packed <c>.nupkg</c>: the driver packages must not pull in the shared libraries the
/// Api and workers use (a user of the driver would otherwise get a second copy of them), and <c>Driver.OS</c> must carry
/// <c>Storage.DomainService.dll</c> inside the package.
/// </summary>
public class PackageDependencyTests
{
    private static readonly string[] ForbiddenDependencies =
        ["Blocks.Distributed", "Blocks.DataAccess", "Blocks.Notifications", "Blocks.Hosting"];

    private static readonly Dictionary<string, string> Projects = new()
    {
        ["SeliseBlocks.Driver.OS"] = "src/Drivers/Blocks.Driver/Blocks.Driver.csproj",
        ["SeliseBlocks.Secrets.OS"] = "src/Shared/Blocks.Secrets/Blocks.Secrets.csproj",
    };

    private static readonly Dictionary<string, Lazy<string>> Packed = Projects.ToDictionary(
        p => p.Key, p => new Lazy<string>(() => Pack(p.Key, p.Value)));

    [Theory]
    [InlineData("SeliseBlocks.Driver.OS")]
    [InlineData("SeliseBlocks.Secrets.OS")]
    public void Package_has_no_shared_library_dependency(string package)
    {
        var dependencies = Dependencies(Packed[package].Value);

        dependencies.Should().NotBeEmpty();
        dependencies.Should().NotContain(id => ForbiddenDependencies.Any(f => id.StartsWith(f, StringComparison.OrdinalIgnoreCase)),
            "the package must stand alone; shared code goes through an interface with an in-package default");
    }

    [Fact]
    public void Driver_package_carries_the_storage_domain_service_and_depends_on_Secrets()
    {
        var path = Packed["SeliseBlocks.Driver.OS"].Value;
        using var archive = ZipFile.OpenRead(path);
        var libs = archive.Entries.Select(e => e.FullName).Where(n => n.StartsWith("lib/", StringComparison.Ordinal)).ToList();

        libs.Should().Contain(n => n.EndsWith("/Storage.DomainService.dll", StringComparison.Ordinal));
        libs.Should().Contain(n => n.EndsWith("/Blocks.Driver.dll", StringComparison.Ordinal));
        libs.Should().NotContain(n => n.EndsWith("/Blocks.Secrets.dll", StringComparison.Ordinal),
            "Secrets stays its own package so its types load once");
        Dependencies(path).Should().Contain("SeliseBlocks.Secrets.OS");
    }

    private static List<string> Dependencies(string package)
    {
        using var archive = ZipFile.OpenRead(package);
        var nuspec = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal));
        using var stream = nuspec.Open();
        return XDocument.Load(stream).Descendants()
            .Where(e => e.Name.LocalName == "dependency")
            .Select(e => (string)e.Attribute("id")!)
            .ToList();
    }

    private static string Pack(string package, string project)
    {
        var root = ServerRoot();
        var output = Path.Combine(Path.GetTempPath(), "blocks-pack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        var start = new ProcessStartInfo("dotnet", $"pack \"{Path.Combine(root, project)}\" -c Release -o \"{output}\" --nologo")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        var stderr = process.StandardError.ReadToEndAsync();
        var text = process.StandardOutput.ReadToEnd() + stderr.Result;
        process.WaitForExit();
        process.ExitCode.Should().Be(0, text);
        return Directory.GetFiles(output, package + ".*.nupkg").Single(f => !f.EndsWith(".symbols.nupkg", StringComparison.Ordinal));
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
