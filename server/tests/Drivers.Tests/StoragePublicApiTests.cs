using FluentAssertions;
using Storage.DomainService.Services;
using StorageDriver;

namespace Drivers.Tests;

/// <summary>
/// <c>SeliseBlocks.Driver.OS</c> replaces <c>SeliseBlocks.StorageDriver.OS</c> 4.2.0 by swapping the package reference,
/// so every public (and protected) type and member of its two assemblies must still exist unchanged. The baselines are
/// descriptions (<see cref="ApiSurface"/>) of the two dlls inside the 4.2.0 package. Additions are allowed; a removal or
/// any change of a type, signature, modifier, base type, interface or constant fails here.
/// </summary>
public class StoragePublicApiTests
{
    [Theory]
    [InlineData("StorageDriver.OS-4.2.0.Storage.Driver.api.txt", typeof(IStorageDriverService))]
    [InlineData("StorageDriver.OS-4.2.0.Storage.DomainService.api.txt", typeof(FileManagementService))]
    public void Public_api_of_StorageDriver_OS_4_2_0_is_unchanged(string baseline, Type anchor)
    {
        var expected = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Baselines", baseline))
            .Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        var actual = ApiSurface.Describe(anchor.Assembly);

        expected.Should().NotBeEmpty();
        var missing = expected.Where(l => !actual.Contains(l)).ToList();
        missing.Should().BeEmpty("these lines of the 4.2.0 public API are gone or changed in {0}", anchor.Assembly.GetName().Name);
    }

    [Fact]
    public void The_driver_assembly_keeps_the_identity_of_StorageDriver_OS_and_is_newer()
    {
        var name = typeof(IStorageDriverService).Assembly.GetName();
        name.Name.Should().Be("Storage.Driver");
        name.Version.Should().BeGreaterThan(new Version(4, 2, 0, 0));
        typeof(FileManagementService).Assembly.GetName().Version.Should().BeGreaterThan(new Version(1, 0, 0, 0));
    }
}
