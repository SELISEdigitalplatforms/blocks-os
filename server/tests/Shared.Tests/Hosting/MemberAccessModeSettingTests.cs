using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using FluentAssertions;
using Microsoft.Extensions.Configuration;

namespace Shared.Tests.Hosting;

/// <summary>SPEC36 §6.8: <c>MemberAccessMode</c> from configuration, the same way as the root tenant guard mode.</summary>
public class MemberAccessModeSettingTests
{
    private readonly Dictionary<string, string?> _environment = new();

    private string? Apply(Dictionary<string, string?> values) =>
        MemberAccessModeSetting.Apply(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            name => _environment.GetValueOrDefault(name),
            (name, value) => _environment[name] = value);

    [Fact]
    public void Configured_mode_is_copied_to_the_environment_variable()
    {
        Apply(new() { ["MemberAccessMode"] = "Audit" }).Should().Be("Audit");

        _environment["MemberAccessMode"].Should().Be("Audit");
    }

    [Fact]
    public void An_environment_variable_that_is_already_set_wins()
    {
        _environment["MemberAccessMode"] = "Off";

        Apply(new() { ["MemberAccessMode"] = "Enforce" }).Should().BeNull();

        _environment["MemberAccessMode"].Should().Be("Off");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Nothing_is_copied_when_configuration_has_no_mode(string? configured)
    {
        Apply(new() { ["MemberAccessMode"] = configured }).Should().BeNull();

        _environment.Should().NotContainKey("MemberAccessMode");
    }

    [Fact]
    public void The_value_is_trimmed()
    {
        Apply(new() { ["MemberAccessMode"] = " Audit " }).Should().Be("Audit");

        _environment["MemberAccessMode"].Should().Be("Audit");
    }

    [Fact]
    public void The_key_is_the_name_Genesis_reads()
    {
        MemberAccessModeSetting.Key.Should().Be("MemberAccessMode").And.Be(BlocksConstants.MemberAccessModeEnvironmentVariable);
    }

    [Fact]
    public void The_root_tenant_guard_mode_is_unaffected()
    {
        Apply(new() { ["MemberAccessMode"] = "Audit", ["RootTenantGuardMode"] = "Enforce" });

        _environment.Should().NotContainKey("RootTenantGuardMode");
    }

    [Fact]
    public void Configuration_is_required()
    {
        var act = () => MemberAccessModeSetting.Apply(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void The_real_environment_is_used_by_default()
    {
        var previous = Environment.GetEnvironmentVariable("MemberAccessMode");
        try
        {
            Environment.SetEnvironmentVariable("MemberAccessMode", "Audit");

            MemberAccessModeSetting.Apply(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["MemberAccessMode"] = "Enforce" }).Build())
                .Should().BeNull();
        }
        finally
        {
            Environment.SetEnvironmentVariable("MemberAccessMode", previous);
        }
    }
}
