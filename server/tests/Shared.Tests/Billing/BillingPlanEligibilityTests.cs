using Blocks.Billing;
using FluentAssertions;
using Xunit;

namespace Shared.Tests.Billing;

public sealed class BillingPlanEligibilityTests
{
    private static readonly Dictionary<string, List<string>> _gold = new() { ["tier"] = ["gold", "platinum"], ["any"] = [] };

    [Fact]
    public void Nothing_listed_allows_every_account()
    {
        BillingPlanEligibility.Allows([], new Dictionary<string, List<string>>(), null, null).Should().BeTrue();
        BillingPlanEligibility.Allows(null, null, "CH", null).Should().BeTrue();
    }

    [Theory]
    [InlineData("DE", true)]
    [InlineData("de", true)]
    [InlineData("CH", false)]
    [InlineData(null, false)]
    public void A_listed_country_is_needed(string? country, bool allowed) =>
        BillingPlanEligibility.Allows(["DE", "AT"], null, country, null).Should().Be(allowed);

    [Theory]
    [InlineData("gold", true)]
    [InlineData("Gold", false)]
    [InlineData("silver", false)]
    public void Each_listed_property_needs_one_of_its_values(string tier, bool allowed) =>
        BillingPlanEligibility.Allows([], _gold, null, new Dictionary<string, string> { ["tier"] = tier }).Should().Be(allowed);

    [Fact]
    public void A_missing_property_is_refused()
    {
        BillingPlanEligibility.Allows([], _gold, null, new Dictionary<string, string>()).Should().BeFalse();
        BillingPlanEligibility.Allows([], _gold, null, null).Should().BeFalse();
    }
}
