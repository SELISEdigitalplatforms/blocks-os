using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Actions;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Workflow.DomainService.Actions;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>Actions to the tenant inbox.</summary>
    public sealed class FunctionAppActionRouterTests
    {
        private const string Tenant = "TENANTA";
        private const string OrderCreated = "order.created";
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();

        [Theory]
        [InlineData("TEN*ANT")]
        [InlineData("a{b}")]
        [InlineData("")]
        public void TenantIdsWithGlobCharacters_AreRefused(string tenantId)
            => FunctionAppTenantIds.IsValid(tenantId).Should().BeFalse();

        private static BlocksAction Action() => new() { Id = "evt-1", Action = OrderCreated, Time = DateTime.UtcNow, DataJson = """{"id":1}""" };

        private const string NotifySettings = """{ "triggers": ["action"], "actions": ["order.created"] }""";

        private readonly Mock<IDelegationGrantFactory> _grants = new();
        private readonly Mock<IDelegationGrantStore> _grantStore = new();
        private IFunctionSenderSigner _signer = new FunctionSenderSigner((System.Security.Cryptography.ECDsa?)null);

        private FunctionAppActionRouter Router(out Mock<IActionInboxDelivery> inbox, string? deployedCommitId = "c1", string otherSettings = """{ "triggers": ["http"], "actions": ["order.created"] }""")
        {
            _tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(new FunctionAppTenantEntity { TenantId = Tenant, DeployedCommitId = deployedCommitId });
            var commits = new Mock<IWorkspaceCommitRepository>();
            commits.Setup(c => c.GetAsync(Tenant, "c1", It.IsAny<CancellationToken>())).ReturnsAsync(new WorkspaceCommitEntity
            {
                Id = "c1",
                Files =
                [
                    new WorkspaceFileRef { Path = "functions/notify.ts", Hash = "s1" },
                    new WorkspaceFileRef { Path = ".blocks/functions/notify.json", Hash = "h1" },
                    new WorkspaceFileRef { Path = "functions/other.ts", Hash = "s2" },
                    new WorkspaceFileRef { Path = ".blocks/functions/other.json", Hash = "h2" },
                ],
            });
            var blobs = new Mock<IWorkspaceBlobRepository>();
            blobs.Setup(b => b.GetManyAsync(Tenant, It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Dictionary<string, string>
            {
                ["h1"] = NotifySettings,
                ["h2"] = otherSettings,
            });
            inbox = new Mock<IActionInboxDelivery>();
            var delegation = new ActionRouterDelegation(_grants.Object, _grantStore.Object, _signer, NullLogger<ActionRouterDelegation>.Instance);
            return new FunctionAppActionRouter(_tenants.Object, commits.Object, blobs.Object, inbox.Object, delegation, NullLogger<FunctionAppActionRouter>.Instance);
        }

        [Fact]
        public async Task NothingDeployed_DropsTheAction_AndWritesNothing()
        {
            var router = Router(out var inbox, deployedCommitId: null);

            await router.RouteAsync(Tenant, Action());

            inbox.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task WritesOneInboxItemPerSubscribedFunctionWithTheActionTrigger()
        {
            var router = Router(out var inbox);

            await router.RouteAsync(Tenant, Action());

            inbox.Verify(i => i.DeliverAsync(Tenant, It.Is<InboxItem>(item => item.FunctionId == "notify" && item.IdempotencyKey.EndsWith(".notify", StringComparison.Ordinal) && item.RequestId == "evt-1"), It.IsAny<CancellationToken>()), Times.Once);
            inbox.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task OneSubscriberThatCannotBeWritten_DoesNotStopTheOthers()
        {
            var router = Router(out var inbox, otherSettings: NotifySettings);
            inbox.Setup(i => i.DeliverAsync(Tenant, It.Is<InboxItem>(item => item.FunctionId == "notify"), It.IsAny<CancellationToken>())).ReturnsAsync(InboxDeliveryResult.Failed);
            inbox.Setup(i => i.DeliverAsync(Tenant, It.Is<InboxItem>(item => item.FunctionId == "other"), It.IsAny<CancellationToken>())).ReturnsAsync(InboxDeliveryResult.Written);

            await router.RouteAsync(Tenant, Action());

            inbox.Verify(i => i.DeliverAsync(Tenant, It.Is<InboxItem>(item => item.FunctionId == "other"), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task TheInboxItemCarriesTheSenderOfTheMessage_ButNeverItsToken()
        {
            var router = Router(out var inbox);
            InboxItem? written = null;
            inbox.Setup(i => i.DeliverAsync(Tenant, It.IsAny<InboxItem>(), It.IsAny<CancellationToken>())).Callback<string, InboxItem, CancellationToken>((_, item, _) => written = item).ReturnsAsync(InboxDeliveryResult.Written);
            BlocksContext.SetContext(BlocksContext.Create(Tenant, ["admin"], "u-1", true, string.Empty, "o-1", DateTime.MinValue, "user@example.com", ["orders::read"], "user", string.Empty, string.Empty, "secret-oauth-token", Tenant, "app.example.com"), true);
            try
            {
                await router.RouteAsync(Tenant, Action());
            }
            finally
            {
                BlocksContext.SetContext(null, false);
            }

            written!.Sender.Should().Be("""{"tenantId":"TENANTA","userId":"u-1","organizationId":"o-1","roles":["admin"],"permissions":["orders::read"],"email":"user@example.com","isAuthenticated":true,"impersonated":false,"applicationDomain":"app.example.com"}""");
            written.Sender.Should().NotContain("secret-oauth-token");
        }

        [Fact]
        public void ASenderOverThePodLimits_IsLeftOut_SoThePodDoesNotRefuseTheItem()
        {
            var longEmail = new string('e', ActionSenderJson.MaxTextChars + 1);
            ActionSenderJson.Of(BlocksContext.Create(Tenant, [], "u", true, null, null, DateTime.MinValue, longEmail, [], null, null, null, null, Tenant)).Should().BeNull();
            var manyRoles = Enumerable.Range(0, ActionSenderJson.MaxListItems + 1).Select(i => $"r{i}");
            ActionSenderJson.Of(BlocksContext.Create(Tenant, manyRoles, "u", true, null, null, DateTime.MinValue, null, [], null, null, null, null, Tenant)).Should().BeNull();
            ActionSenderJson.Of(null).Should().BeNull();
        }

        private const string Grant = "dg_aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

        private async Task<InboxItem?> RouteWithUserAsync(InboxDeliveryResult result)
        {
            var router = Router(out var inbox);
            InboxItem? written = null;
            inbox.Setup(i => i.DeliverAsync(Tenant, It.IsAny<InboxItem>(), It.IsAny<CancellationToken>())).Callback<string, InboxItem, CancellationToken>((_, item, _) => written = item).ReturnsAsync(result);
            BlocksContext.SetContext(BlocksContext.Create(Tenant, ["admin"], "u-1", true, string.Empty, "o-1", DateTime.MinValue, "user@example.com", [], "user", string.Empty, string.Empty, string.Empty, Tenant, "app.example.com"), true);
            try
            {
                await router.RouteAsync(Tenant, Action());
            }
            finally
            {
                BlocksContext.SetContext(null, false);
            }
            return written;
        }

        [Fact]
        public async Task WithTheSenderKey_EachItemGetsAChainedGrant_AndTheSenderSignedForIt()
        {
            using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
            _signer = new FunctionSenderSigner(key);
            _grants.Setup(g => g.CreateForSendAsync(null)).ReturnsAsync(Grant);

            var written = await RouteWithUserAsync(InboxDeliveryResult.Written);

            written!.Grant.Should().Be(Grant);
            var input = System.Text.Encoding.UTF8.GetBytes(FunctionSenderSigner.SenderInput(Tenant, Grant, written.Sender!));
            key.VerifyData(input, Convert.FromBase64String(written.SenderSig!), System.Security.Cryptography.HashAlgorithmName.SHA256).Should().BeTrue();
            _grantStore.Verify(s => s.DeleteAsync(It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData(InboxDeliveryResult.Duplicate)]
        [InlineData(InboxDeliveryResult.InboxFull)]
        public async Task AnItemThatWasNotWritten_HasItsGrantRemovedAtOnce(InboxDeliveryResult result)
        {
            using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
            _signer = new FunctionSenderSigner(key);
            _grants.Setup(g => g.CreateForSendAsync(null)).ReturnsAsync(Grant);

            await RouteWithUserAsync(result);

            _grantStore.Verify(s => s.DeleteAsync(Grant), Times.Once);
        }

        [Fact]
        public async Task WithoutTheSenderKey_NoGrantIsMade_AndTheItemCarriesNone()
        {
            var written = await RouteWithUserAsync(InboxDeliveryResult.Written);

            written!.Grant.Should().BeNull();
            written.SenderSig.Should().BeNull();
            _grants.Verify(g => g.CreateForSendAsync(It.IsAny<TimeSpan?>()), Times.Never);
        }
    }
}
