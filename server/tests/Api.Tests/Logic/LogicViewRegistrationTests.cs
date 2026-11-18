using Api.Composition;
using Blocks.Hosting.Configuration;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Logic;

/// <summary>
/// <c>AddLogicArea</c> re-registers logic's services with logic's configuration view by reading each descriptor's
/// <c>ImplementationType</c>, which throws for a keyed descriptor on .NET 8+. A keyed service another area registered
/// earlier must be skipped, not crash the host.
/// </summary>
public sealed class LogicViewRegistrationTests
{
    private interface IKeyedProbe;

    private sealed class KeyedProbe : IKeyedProbe;

    [Fact]
    public void A_keyed_service_registered_before_the_logic_area_is_skipped_and_kept()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddKeyedSingleton<IKeyedProbe, KeyedProbe>("another-area");

        var add = () => services.AddLogicArea(configuration, new AreaConfiguration(configuration));

        add.Should().NotThrow();
        services.Should().Contain(d => d.IsKeyedService && Equals(d.ServiceKey, "another-area") && d.ServiceType == typeof(IKeyedProbe));
    }
}
