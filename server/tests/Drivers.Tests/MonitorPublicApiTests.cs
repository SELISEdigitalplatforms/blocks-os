using System.Text.RegularExpressions;
using FluentAssertions;
using ObservabilityDriver;

namespace Drivers.Tests;

/// <summary>
/// <c>SeliseBlocks.Driver.OS</c> replaces <c>SeliseBlocks.MonitorDriver.OS</c> 5.0.0. The facade assembly
/// (<c>Observability.Driver</c>) keeps every public type and member. The baseline describes the 5.0.0
/// <c>Observability.Driver.dll</c>; 5.0.0 is not on nuget.org (nearest there: 4.1.0), so it was built from the
/// cut-off source (<c>import/blocks-monitor/server/Observability.Driver</c>, version 5.0.0) and described with
/// <see cref="ApiSurface"/>.
/// <para>
/// Design §6.5: the domain types in the signatures use the merged namespaces. The old bundled
/// <c>Alert.DomainService</c> used <c>DomainService.*</c>; the same types are now <c>Monitor.DomainService.*</c>. That
/// one rename is applied to the baseline before comparing; nothing else may change.
/// </para>
/// </summary>
public partial class MonitorPublicApiTests
{
    private const string Baseline = "MonitorDriver.OS-5.0.0.Observability.Driver.api.txt";

    [Fact]
    public void Public_api_of_MonitorDriver_OS_5_0_0_is_unchanged()
    {
        var expected = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Baselines", Baseline))
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Select(l => OldDomainNamespace().Replace(l, "Monitor.DomainService."))
            .ToList();
        var actual = ApiSurface.Describe(typeof(IObservabilityDriverService).Assembly);

        expected.Should().HaveCountGreaterThan(30);
        var missing = expected.Where(l => !actual.Contains(l)).ToList();
        missing.Should().BeEmpty("these lines of the 5.0.0 public API are gone or changed");
    }

    [Fact]
    public void The_facade_keeps_the_identity_of_MonitorDriver_OS_and_is_newer()
    {
        var name = typeof(IObservabilityDriverService).Assembly.GetName();
        name.Name.Should().Be("Observability.Driver");
        name.Version.Should().BeGreaterThan(new Version(5, 0, 0, 0));
    }

    /// <summary><c>DomainService.</c> at the start of a type name (not already inside <c>Monitor.DomainService.</c>).</summary>
    [GeneratedRegex(@"(?<![\w.])DomainService\.")]
    private static partial Regex OldDomainNamespace();
}
