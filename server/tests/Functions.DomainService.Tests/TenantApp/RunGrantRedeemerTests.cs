using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp.RunGrants;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>The IAM exchange of a run grant: fresh every time, only inside its own flow, bounded in time.</summary>
    public sealed class RunGrantRedeemerTests
    {
        private const string Tenant = "TENANTA";
        private const string GrantId = "dg_00000000000000000000000000000000000000000000000000000000000000aa";

        private readonly Mock<IDelegatedTokenProvider> _provider = new();
        private readonly Mock<ITenants> _tenants = new();

        public RunGrantRedeemerTests()
        {
            _tenants.Setup(t => t.GetTenantByID(Tenant)).Returns(new Tenant
            {
                TenantId = Tenant,
                DbConnectionString = "unused",
                JwtTokenParameters = new JwtTokenParameters { PrivateCertificatePassword = "test", IssueDate = DateTime.UtcNow },
            });
        }

        private GenesisRunGrantRedeemer Redeemer(TimeSpan? timeout = null)
            => new(_provider.Object, _tenants.Object, NullLogger<GenesisRunGrantRedeemer>.Instance) { Timeout = timeout ?? TimeSpan.FromSeconds(10) };

        [Fact]
        public async Task Redeem_GivesTheGrantAndTenantOnlyToTheExchange_AndDropsTheCachedToken()
        {
            string? seenGrant = null;
            string? seenTenant = null;
            _provider.Setup(p => p.GetTokenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() =>
            {
                seenGrant = DelegatedTokenContext.Current;
                seenTenant = BlocksContext.GetContext()?.TenantId;
                return "minted";
            });

            var token = await Redeemer().RedeemAsync(Tenant, GrantId);

            token.Should().Be("minted");
            (seenGrant, seenTenant).Should().Be((GrantId, Tenant));
            DelegatedTokenContext.Current.Should().BeNull("the grant never leaks back into the request");
            _provider.Verify(p => p.Invalidate(GrantId), Times.Once);
        }

        [Fact]
        public async Task Redeem_WhenIamHangs_GivesNoTokenAfterTheTimeout()
        {
            _provider.Setup(p => p.GetTokenAsync(It.IsAny<CancellationToken>()))
                .Returns<CancellationToken>(async ct => { await Task.Delay(Timeout.Infinite, ct); return "late"; });

            (await Redeemer(TimeSpan.FromMilliseconds(50)).RedeemAsync(Tenant, GrantId)).Should().BeNull();
            _provider.Verify(p => p.Invalidate(GrantId), Times.Once);
        }

        [Fact]
        public async Task Redeem_OfAMalformedGrantId_NeverCallsIam()
        {
            (await Redeemer().RedeemAsync(Tenant, "not-a-grant")).Should().BeNull();
            _provider.Verify(p => p.GetTokenAsync(It.IsAny<CancellationToken>()), Times.Never);
        }
    }
}
