using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Actions;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.RunGrants;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Workflow.DomainService.Actions;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>Tenant-scoped logins (ACL scope, one issue under concurrency, rotation signal) and Actions to the inbox.</summary>
    public sealed class FunctionAppLoginAndActionTests
    {
        private const string Tenant = "TENANTA";
        private const string RedisUser = "fn-app-TENANTA";
        private const string OrderCreated = "order.created";
        private readonly Mock<IFunctionAppTenantRepository> _tenants = new();
        private readonly (StackExchange.Redis.IDatabase Database, FakeRedisDatabase Fake) _redis = FakeRedisDatabase.Create();
        private readonly Mock<ICacheClient> _cache = new();
        private readonly Mock<IActionRunGrantService> _actionGrants = new();

        public FunctionAppLoginAndActionTests()
        {
            _cache.Setup(c => c.CacheDatabase()).Returns(_redis.Database);
        }

        [Fact]
        public void RedisAcl_LimitsKeysAndChannelsToTheTenant_AndDropsAdminAndListingCommands()
        {
            var args = RedisAclLoginIssuer.AclArguments(Tenant, RedisUser, "pw").Select(a => a.ToString()).ToList();

            args.Should().Contain(["~fn:{TENANTA}:*", "&fn:{TENANTA}:*", "-@admin", "-@dangerous", "-scan", "-keys", "-pubsub", "-function"]);
            args.Should().NotContain(a => a.StartsWith('~') && a != "~fn:{TENANTA}:*");
            args.IndexOf("reset").Should().BeLessThan(args.IndexOf("+@all"));
        }

        [Theory]
        [InlineData("TEN*ANT")]
        [InlineData("a{b}")]
        [InlineData("")]
        public void TenantIdsWithGlobCharacters_CannotGetALogin(string tenantId)
            => FunctionAppTenantIds.IsValid(tenantId).Should().BeFalse();

        [Fact]
        public async Task LoginsAlreadyIssued_AreReturnedWithoutIssuingAgain()
        {
            var parts = Parts(out var redis, out var secrets, out _);
            _tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FunctionAppTenantEntity { TenantId = Tenant, RedisUser = RedisUser, LoginsIssuedAt = DateTime.UtcNow });
            secrets.Setup(s => s.GetAsync(Tenant, TenantLoginSecretNames.RedisLogin, It.IsAny<CancellationToken>())).ReturnsAsync("stored");

            var logins = await new TenantLoginService(_tenants.Object, parts, _cache.Object, NullLogger<TenantLoginService>.Instance).GetOrIssueAsync(Tenant);

            logins.RedisPassword.Should().Be("stored");
            redis.Verify(r => r.ApplyAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task WhileAnotherInstanceIssues_TheCallWaitsAndReturnsWhatItIssued()
        {
            var parts = Parts(out var redis, out var secrets, out _);
            var reads = 0;
            _tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(() => ++reads < 2
                ? new FunctionAppTenantEntity { TenantId = Tenant }
                : new FunctionAppTenantEntity { TenantId = Tenant, RedisUser = RedisUser, LoginsIssuedAt = DateTime.UtcNow });
            secrets.Setup(s => s.GetAsync(Tenant, TenantLoginSecretNames.RedisLogin, It.IsAny<CancellationToken>())).ReturnsAsync("theirs");
            _redis.Fake.On("StringSetAsync", _ => false); // the lock is held elsewhere

            var service = new TenantLoginService(_tenants.Object, parts, _cache.Object, NullLogger<TenantLoginService>.Instance) { Pause = (_, _) => Task.CompletedTask };
            var logins = await service.GetOrIssueAsync(Tenant);

            logins.RedisPassword.Should().Be("theirs");
            redis.Verify(r => r.ApplyAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Rotation_SetsNewPasswords_AndSignalsLoginsRotated()
        {
            var parts = Parts(out var redis, out var secrets, out var signals);
            _tenants.Setup(t => t.GetAsync(Tenant, It.IsAny<CancellationToken>())).ReturnsAsync(new FunctionAppTenantEntity { TenantId = Tenant, Version = 7 });
            _redis.Fake.On("StringSetAsync", _ => true);

            await new TenantLoginService(_tenants.Object, parts, _cache.Object, NullLogger<TenantLoginService>.Instance).RotateAsync(Tenant, "admin");

            secrets.Verify(s => s.SetAsync(Tenant, TenantLoginSecretNames.RedisLogin, It.Is<string>(p => p.Length == 64), It.IsAny<CancellationToken>()));
            redis.Verify(r => r.ApplyAsync(Tenant, RedisUser, It.IsAny<string>(), It.IsAny<CancellationToken>()));
            signals.Verify(s => s.LoginsRotatedAsync(Tenant, 7, It.IsAny<CancellationToken>()));
        }

        private static TenantLoginParts Parts(out Mock<ITenantRedisLoginIssuer> redis, out Mock<ITenantLoginSecretStore> secrets, out Mock<IFunctionAppChangeSignals> signals)
        {
            redis = new Mock<ITenantRedisLoginIssuer>();
            secrets = new Mock<ITenantLoginSecretStore>();
            signals = new Mock<IFunctionAppChangeSignals>();
            return new TenantLoginParts(redis.Object, Mock.Of<ITenantMongoLoginIssuer>(), new NoBusRuleIssuer(), secrets.Object, signals.Object);
        }

        // ---------------------------------------------------------------- Actions

        private static BlocksAction Action() => new() { Id = "evt-1", Action = OrderCreated, Time = DateTime.UtcNow, DataJson = """{"id":1}""" };

        private const string NotifySettings = """{ "triggers": ["action"], "actions": ["order.created"] }""";

        private FunctionAppActionRouter Router(out Mock<ITenantInboxWriter> inbox, string? deployedCommitId = "c1", string notifySettings = NotifySettings)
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
                ["h1"] = notifySettings,
                ["h2"] = """{ "triggers": ["http"], "actions": ["order.created"] }""",
            });
            inbox = new Mock<ITenantInboxWriter>();
            return new FunctionAppActionRouter(_tenants.Object, commits.Object, blobs.Object, inbox.Object, _actionGrants.Object, NullLogger<FunctionAppActionRouter>.Instance);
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

            inbox.Verify(i => i.WriteAsync(Tenant, It.Is<InboxItem>(item => item.FunctionId == "notify" && item.IdempotencyKey.EndsWith(".notify", StringComparison.Ordinal) && item.RequestId == "evt-1"), It.IsAny<CancellationToken>()), Times.Once);
            inbox.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task TheInboxItemCarriesTheSenderOfTheMessage_ButNeverItsToken()
        {
            var router = Router(out var inbox);
            InboxItem? written = null;
            inbox.Setup(i => i.WriteAsync(Tenant, It.IsAny<InboxItem>(), It.IsAny<CancellationToken>())).Callback<string, InboxItem, CancellationToken>((_, item, _) => written = item).Returns(Task.CompletedTask);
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
        public async Task AFunctionWithoutActionGrantAttempts_GetsNoGrant()
        {
            var router = Router(out _);

            await router.RouteAsync(Tenant, Action());

            _actionGrants.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task AFunctionWithActionGrantAttempts_GetsAGrantOfTheMessagesSender_BeforeItsInboxItem_AndTheItemHoldsNoGrant()
        {
            const string held = "dg_00000000000000000000000000000000000000000000000000000000000000aa";
            var router = Router(out var inbox, notifySettings: """{ "triggers": ["action"], "actions": ["order.created"], "actionGrantAttempts": 3 }""");
            var order = new List<string>();
            ActionGrantSender? asked = null;
            _actionGrants.Setup(g => g.HoldAsync(Tenant, "evt-1", It.Is<IReadOnlyList<ActionGrantTarget>>(t => t.SequenceEqual(new[] { new ActionGrantTarget("notify", 3) })), It.IsAny<ActionGrantSender>(), It.IsAny<CancellationToken>()))
                .Callback<string, string, IReadOnlyList<ActionGrantTarget>, ActionGrantSender, CancellationToken>((_, _, _, sender, _) => { asked = sender; order.Add("grant"); })
                .Returns(Task.CompletedTask);
            InboxItem? written = null;
            inbox.Setup(i => i.WriteAsync(Tenant, It.IsAny<InboxItem>(), It.IsAny<CancellationToken>()))
                .Callback<string, InboxItem, CancellationToken>((_, item, _) => { written = item; order.Add("inbox"); })
                .Returns(Task.CompletedTask);
            DelegatedTokenContext.Set(held);
            try
            {
                await router.RouteAsync(Tenant, Action());
            }
            finally
            {
                DelegatedTokenContext.Clear();
            }

            order.Should().Equal("grant", "inbox");
            asked!.HeldGrantId.Should().Be(held);
            written!.ToString().Should().NotContain(held);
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
    }
}
