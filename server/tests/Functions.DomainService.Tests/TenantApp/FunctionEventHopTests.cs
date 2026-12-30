using FluentAssertions;
using Functions.DomainService.Nodes;
using OpenTelemetry;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>The send depth a workflow Function step passes to the function it calls (loop limit).</summary>
    public sealed class FunctionEventHopTests
    {
        private const string Tenant = "TENANTA";

        private static FunctionCallRequest Call(EventHop? hop) =>
            new(new Uri("https://fn.example.com/api/fn/orders"), "POST", new Dictionary<string, string>(), "{}", "token", Tenant, 30, "e:n:0", hop);

        [Fact]
        public void TheDepth_GoesAsOnePlatformHeader_WithoutASignature()
        {
            using var request = FunctionGatewayCall.Build(Call(new EventHop(2)));

            request.Headers.GetValues(EventHop.Header).Should().Equal("2");
            request.Headers.Contains(EventHop.Header + "-sig").Should().BeFalse();
        }

        [Fact]
        public void NoDepth_SendsNoHopHeader()
        {
            using var request = FunctionGatewayCall.Build(Call(null));

            request.Headers.Contains(EventHop.Header).Should().BeFalse();
        }

        [Theory]
        [InlineData("3", 3)]
        [InlineData("100", 100)]
        [InlineData("0", null)]
        [InlineData("101", null)]
        [InlineData("-1", null)]
        [InlineData("x", null)]
        [InlineData(null, null)]
        public void TheDepth_ComesFromTheRunsGenesisBaggage(string? baggage, int? expected)
        {
            var before = Baggage.Current;
            try
            {
                Baggage.Current = baggage is null ? default : Baggage.Create(new Dictionary<string, string> { [EventHop.BaggageKey] = baggage });

                (ActionFunctionNode.HopOf()?.Hop).Should().Be(expected);
            }
            finally
            {
                Baggage.Current = before;
            }
        }

        [Fact]
        public void AStepCannotSetTheHopHeaderItself()
        {
            var set = () => FunctionCallRequestBuilder.Headers(new Dictionary<string, string> { [EventHop.Header] = "0" });

            set.Should().Throw<FunctionCallSetupException>();
        }
    }
}
