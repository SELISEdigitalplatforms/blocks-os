using System.IO.Compression;
using System.Xml.Linq;
using FluentAssertions;

namespace Drivers.Tests;

/// <summary>
/// What a consumer gets from the packed <c>.nupkg</c>: the driver packages must not pull in the shared libraries the
/// Api and workers use (a user of the driver would otherwise get a second copy of them), and <c>Driver.OS</c> must carry
/// <c>Storage.DomainService.dll</c> inside the package, next to <c>Storage.Driver.dll</c> (the assembly name of
/// <c>StorageDriver.OS</c> 4.2.0, so one name resolves to 5.0.0).
/// </summary>
[Collection(PackCollection.Name)]
public class PackageDependencyTests(PackFixture packs)
{
    private static readonly string[] ForbiddenDependencies =
        ["Blocks.Distributed", "Blocks.DataAccess", "Blocks.Notifications", "Blocks.Hosting"];

    private const string DriverProject = "src/Drivers/Blocks.Driver/Blocks.Driver.csproj";
    private const string SecretsProject = "src/Shared/Blocks.Secrets/Blocks.Secrets.csproj";

    [Theory]
    [InlineData("SeliseBlocks.Driver.OS", DriverProject)]
    [InlineData("SeliseBlocks.Secrets.OS", SecretsProject)]
    public void Package_has_no_shared_library_dependency(string package, string project)
    {
        var dependencies = Dependencies(packs.Pack(package, project));

        dependencies.Should().NotBeEmpty();
        dependencies.Should().NotContain(id => ForbiddenDependencies.Any(f => id.StartsWith(f, StringComparison.OrdinalIgnoreCase)),
            "the package must stand alone; shared code goes through an interface with an in-package default");
    }

    [Fact]
    public void Driver_package_carries_the_storage_domain_service_and_depends_on_Secrets()
    {
        var path = packs.Pack("SeliseBlocks.Driver.OS", DriverProject);
        using var archive = ZipFile.OpenRead(path);
        var libs = archive.Entries.Select(e => e.FullName).Where(n => n.StartsWith("lib/", StringComparison.Ordinal)).ToList();

        libs.Should().Contain("lib/net10.0/Storage.DomainService.dll");
        libs.Should().Contain("lib/net10.0/Storage.Driver.dll");
        libs.Should().Contain("lib/net10.0/Localization.DomainService.dll");
        libs.Should().Contain("lib/net10.0/Eurolm.Driver.dll", "the assembly name of Localization.OS 4.0.2");
        // The umbrella (RegisterBlocksDriverServices) next to its parts.
        libs.Should().Contain("lib/net10.0/Blocks.Driver.dll", "the umbrella assembly");
        libs.Should().NotContain(n => n.EndsWith("/Blocks.Secrets.dll", StringComparison.Ordinal),
            "Secrets stays its own package so its types load once");
        Dependencies(path).Should().Contain("SeliseBlocks.Secrets.OS");
        // The bundled Localization.DomainService.dll needs these at run time, so they are declared, not bundled.
        Dependencies(path).Should().Contain(["ClosedXML", "CsvHelper", "Microsoft.Extensions.Http", "Newtonsoft.Json"]);
    }

    [Fact]
    public void Driver_package_carries_the_monitor_part()
    {
        var path = packs.Pack("SeliseBlocks.Driver.OS", DriverProject);
        using var archive = ZipFile.OpenRead(path);
        var libs = archive.Entries.Select(e => e.FullName).Where(n => n.StartsWith("lib/", StringComparison.Ordinal)).ToList();

        // The facade keeps the assembly name of MonitorDriver.OS 5.0.0; the domain code is bundled next to it.
        libs.Should().Contain("lib/net10.0/Observability.Driver.dll");
        libs.Should().Contain("lib/net10.0/Monitor.DomainService.dll");
        libs.Should().NotContain(n => n.EndsWith("/Alert.DomainService.dll", StringComparison.Ordinal));
        // The bundled Monitor.DomainService.dll needs these at run time, so they are declared, not bundled.
        Dependencies(path).Should().Contain(["MailKit", "ClosedXML", "PdfSharp", "FluentValidation", "System.Security.Cryptography.Pkcs"]);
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
}
