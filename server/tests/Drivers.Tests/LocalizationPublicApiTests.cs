using Blocks.EurolmDriver;
using FluentAssertions;

namespace Drivers.Tests;

/// <summary>
/// <c>SeliseBlocks.Driver.OS</c> carries the surface of <c>SeliseBlocks.Localization.OS</c> 4.0.2 (the assembly
/// <c>Eurolm.Driver</c>): <c>IEurolmDriverService</c>, <c>EurolmDriverService</c> and <c>RegisterBlocksEurolmServices</c>.
/// The baseline is a description (<see cref="ApiSurface"/>) of the 4.0.2 dll. The one allowed difference is the merged
/// namespace of the domain types the driver exposes (<c>Eurolm.DomainService.*</c> became <c>Localization.DomainService.*</c>,
/// design 6.5), which the comparison maps before it looks for the line.
/// </summary>
public class LocalizationPublicApiTests
{
    [Fact]
    public void Public_api_of_Localization_OS_4_0_2_is_unchanged()
    {
        var expected = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Baselines", "Localization.OS-4.0.2.Eurolm.Driver.api.txt"))
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Select(l => l.Replace("Eurolm.DomainService.", "Localization.DomainService.", StringComparison.Ordinal))
            .ToList();
        var actual = ApiSurface.Describe(typeof(IEurolmDriverService).Assembly);

        expected.Should().NotBeEmpty();
        expected.Where(l => !actual.Contains(l)).Should().BeEmpty("these lines of the 4.0.2 public API are gone or changed");
    }

    [Fact]
    public void The_driver_assembly_keeps_the_identity_of_Localization_OS_and_is_newer()
    {
        var name = typeof(IEurolmDriverService).Assembly.GetName();
        name.Name.Should().Be("Eurolm.Driver");
        name.Version.Should().BeGreaterThan(new Version(4, 0, 2, 0));
    }
}
