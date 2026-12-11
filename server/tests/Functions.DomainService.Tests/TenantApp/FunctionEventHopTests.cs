using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Functions.DomainService.Nodes;
using Functions.DomainService.TenantApp.Actions;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>The send depth a workflow Function step passes to the function it calls (loop limit).</summary>
    public sealed class FunctionEventHopTests
    {
        private const string Tenant = "TENANTA";

        private static FunctionCallRequest Call(EventHop? hop) =>
            new(new Uri("https://fn.example.com/api/fn/orders"), "POST", new Dictionary<string, string>(), "{}", "token", Tenant, 30, "e:n:0", hop);

        [Fact]
        public void TheSignedDepth_GoesAsTwoPlatformHeaders()
        {
            using var request = FunctionGatewayCall.Build(Call(new EventHop(2, "sig")));

            request.Headers.GetValues(EventHop.Header).Should().Equal("2");
            request.Headers.GetValues(EventHop.SignatureHeader).Should().Equal("sig");
        }

        [Fact]
        public void NoDepth_SendsNoHopHeader()
        {
            using var request = FunctionGatewayCall.Build(Call(null));

            request.Headers.Contains(EventHop.Header).Should().BeFalse();
        }

        [Fact]
        public void TheDepthIsSignedForTheTenant_WithTheSenderKey()
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var signer = new FunctionSenderSigner(key);

            var signature = Convert.FromBase64String(signer.SignHop(Tenant, 3)!);

            key.VerifyData(Encoding.UTF8.GetBytes(FunctionSenderSigner.HopInput(Tenant, 3)), signature, HashAlgorithmName.SHA256).Should().BeTrue();
            key.VerifyData(Encoding.UTF8.GetBytes(FunctionSenderSigner.HopInput("OTHER", 3)), signature, HashAlgorithmName.SHA256).Should().BeFalse();
            new FunctionSenderSigner((ECDsa?)null).SignHop(Tenant, 3).Should().BeNull();
        }

        [Fact]
        public void AStepCannotSetTheHopHeadersItself()
        {
            var set = () => FunctionCallRequestBuilder.Headers(new Dictionary<string, string> { [EventHop.Header] = "0" });

            set.Should().Throw<FunctionCallSetupException>();
        }
    }
}
