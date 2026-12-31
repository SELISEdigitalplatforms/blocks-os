using Api.Composition;
using Microsoft.Extensions.Configuration;

namespace Api.Tests.Composition;

/// <summary>Billing runs in OS only when <c>Billing:Enabled</c> is true in OS's settings document.</summary>
public class BillingSwitchTests
{
    [Theory]
    [InlineData("true", true)]
    [InlineData("True", true)]
    [InlineData("false", false)]
    [InlineData("", false)]
    [InlineData("a-tenant-id", false)]
    [InlineData(null, false)]
    public void Billing_is_on_only_when_the_switch_is_true(string? value, bool on) =>
        Assert.Equal(on, BlocksBillingDriverRegistration.IsConfigured(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Billing:Enabled"] = value }).Build()));
}
