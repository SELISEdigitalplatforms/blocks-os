using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.RunGrants;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// Run grants for Action runs (old event runs' delegated token): OS holds them when it routes the Action, from the
    /// message's own delegation grant. Off by default; never for another tenant, user or a client; never throws.
    /// </summary>
    public sealed class ActionRunGrantServiceTests
    {
        private const string Tenant = "TENANTA";
        private const string User = "u-1";
        private const string Org = "o-1";
        private const string EventId = "evt-1";
        private const string HeldId = "dg_00000000000000000000000000000000000000000000000000000000000000aa";
        private const string NewGrantId = "dg_00000000000000000000000000000000000000000000000000000000000000bb";

        private readonly Mock<IRunGrantStore> _store = new();
        private readonly Mock<IDelegationGrantStore> _grants = new();
        private readonly Mock<IFunctionAppAuditWriter> _audit = new();
        private readonly FunctionAppOptions _options = new() { RunGrants = { Enabled = true } };
        private readonly DateTimeOffset _now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
        private readonly List<RunGrantRecord> _stored = [];

        public ActionRunGrantServiceTests()
        {
            _grants.Setup(g => g.CreateAsync(It.IsAny<BlocksContext>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan?>())).ReturnsAsync(NewGrantId);
            _grants.Setup(g => g.GetAsync(HeldId)).ReturnsAsync(Held());
            _store.Setup(s => s.HoldAsync(It.IsAny<RunGrantRecord>(), It.IsAny<RunGrantCaps>(), _now))
                .Callback<RunGrantRecord, RunGrantCaps, DateTimeOffset>((r, _, _) => _stored.Add(r))
                .ReturnsAsync(RunGrantHoldOutcome.Held);
        }

        private ActionRunGrantService Service()
        {
            var clock = new Mock<TimeProvider>();
            clock.Setup(c => c.GetUtcNow()).Returns(_now);
            return new ActionRunGrantService(Options.Create(_options), new RunGrantParts(_store.Object, _grants.Object, Mock.Of<IRunGrantRedeemer>(), _audit.Object),
                NullLogger<ActionRunGrantService>.Instance, clock.Object);
        }

        private static DelegationGrantRecord Held(string tenant = Tenant, string user = User, string session = "")
            => new() { TenantId = tenant, UserId = user, OrganizationId = Org, TokenVersion = "7", SecurityStamp = "stamp", ImpersonationSessionId = session, OriginalTenantId = session == "" ? "" : "ROOT" };

        private static BlocksContext Sender(string tenant = Tenant, string user = User) => TestBlocksContext.Create(tenant, user, Org)!;

        private static readonly ActionGrantTarget[] Notify = [new("notify", 3)];

        private Task Hold(ActionGrantSender sender, IReadOnlyList<ActionGrantTarget>? targets = null) => Service().HoldAsync(Tenant, EventId, targets ?? Notify, sender);

        private void NoGrantMade() => _grants.Verify(g => g.CreateAsync(It.IsAny<BlocksContext>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan?>()), Times.Never);

        [Fact]
        public void TheRunId_IsTheOneTheMigratedCodeUses_PerEventAndFunction()
        {
            // Values of the migration shim's guidOf("event\n<eventId>\n<functionId>") (node, sha256).
            ActionRunIds.Of("evt-1", "notify").Should().Be("ede78c5b-6583-5e0f-be24-10b58c100649");
            ActionRunIds.Of("9f2c-ä", "orders").Should().Be("1ef4b13f-d781-5813-b65f-00c6117d5b9e");
        }

        [Fact]
        public async Task WhenSwitchedOff_MakesNoGrant()
        {
            _options.RunGrants = new FunctionAppOptions.RunGrantOptions { Enabled = false };

            await Hold(new ActionGrantSender(Sender(), HeldId));

            NoGrantMade();
        }

        [Fact]
        public async Task HoldsOneGrantPerFunction_FromTheMessagesGrant_ServingAttemptOneOn_ForTwoHours_AndAuditsIt()
        {
            var sender = Sender();

            await Hold(new ActionGrantSender(sender, HeldId), [new("notify", 3), new("billing", 1)]);

            _grants.Verify(g => g.CreateAsync(sender, "7", "stamp", TimeSpan.FromHours(2)), Times.Exactly(2));
            _stored.Should().BeEquivalentTo(new[]
            {
                new RunGrantRecord(Tenant, ActionRunIds.Of(EventId, "notify"), "notify", User, NewGrantId, 3, _now.AddHours(2), FirstAttempt: 1),
                new RunGrantRecord(Tenant, ActionRunIds.Of(EventId, "billing"), "billing", User, NewGrantId, 1, _now.AddHours(2), FirstAttempt: 1),
            });
            _audit.Verify(a => a.WriteAsync(Tenant, "runGrant.hold", User, It.Is<IReadOnlyDictionary<string, string>>(d =>
                d["source"] == "action" && d["functionId"] == "notify" && !d.Values.Contains(HeldId) && !d.Values.Contains(NewGrantId)), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task ASenderOfAnotherTenant_GetsNoGrant()
        {
            await Hold(new ActionGrantSender(Sender(tenant: "TENANTB"), HeldId));

            NoGrantMade();
        }

        [Theory]
        [InlineData("TENANTB", User)] // the message holds a grant of another tenant
        [InlineData(Tenant, "u-2")] // ... of another user
        [InlineData(Tenant, "")] // ... a client grant (names no user): old client callers got no token either
        public async Task AHeldGrantThatDoesNotNameTheSender_GivesNoGrant(string tenant, string user)
        {
            _grants.Setup(g => g.GetAsync(HeldId)).ReturnsAsync(Held(tenant, user) with { ClientId = user == "" ? "client-1" : "" });

            await Hold(new ActionGrantSender(Sender(), HeldId));

            NoGrantMade();
        }

        [Fact]
        public async Task NoHeldGrant_OrAnUnsignedSender_GivesNoGrant()
        {
            await Hold(new ActionGrantSender(Sender(), HeldGrantId: null));
            await Hold(new ActionGrantSender(Context: null, HeldId));
            _grants.Setup(g => g.GetAsync(HeldId)).ReturnsAsync(Held() with { SecurityStamp = "" });
            await Hold(new ActionGrantSender(Sender(), HeldId));

            NoGrantMade();
        }

        [Fact]
        public async Task AnImpersonatedSender_KeepsTheSessionOfTheHeldGrant_SoIamChecksItEveryTime()
        {
            _grants.Setup(g => g.GetAsync(HeldId)).ReturnsAsync(Held(session: "imp-1"));
            BlocksContext? delegated = null;
            _grants.Setup(g => g.CreateAsync(It.IsAny<BlocksContext>(), "7", "stamp", It.IsAny<TimeSpan?>()))
                .Callback<BlocksContext, string, string, TimeSpan?>((c, _, _, _) => delegated = c).ReturnsAsync(NewGrantId);

            await Hold(new ActionGrantSender(Sender(), HeldId));

            delegated!.Impersonated.Should().BeTrue();
            delegated.ImpersonationSessionId.Should().Be("imp-1");
            delegated.OriginalTenantId.Should().Be("ROOT");
            delegated.TenantId.Should().Be(Tenant);
        }

        [Theory]
        [InlineData(RunGrantHoldOutcome.AlreadyHeld)] // a redelivered Action: the first grant serves the run
        [InlineData(RunGrantHoldOutcome.TenantFull)]
        [InlineData(RunGrantHoldOutcome.UserFull)]
        public async Task ARefusedHold_DeletesTheNewGrant_AndDoesNotThrow(RunGrantHoldOutcome outcome)
        {
            _store.Setup(s => s.HoldAsync(It.IsAny<RunGrantRecord>(), It.IsAny<RunGrantCaps>(), _now)).ReturnsAsync(outcome);

            await Hold(new ActionGrantSender(Sender(), HeldId));

            _grants.Verify(g => g.DeleteAsync(NewGrantId), Times.Once);
        }

        [Fact]
        public async Task RedisDown_DeletesTheNewGrant_GoesOnWithTheNextFunction_AndDoesNotThrow()
        {
            _store.SetupSequence(s => s.HoldAsync(It.IsAny<RunGrantRecord>(), It.IsAny<RunGrantCaps>(), _now))
                .ThrowsAsync(new TimeoutException("redis"))
                .ReturnsAsync(RunGrantHoldOutcome.Held);

            await Hold(new ActionGrantSender(Sender(), HeldId), [new("notify", 3), new("billing", 2)]);

            _grants.Verify(g => g.DeleteAsync(NewGrantId), Times.Once);
            _audit.Verify(a => a.WriteAsync(Tenant, "runGrant.hold", User, It.Is<IReadOnlyDictionary<string, string>>(d => d["functionId"] == "billing"), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task TheHeldGrantCannotBeRead_GivesNoGrant_AndDoesNotThrow()
        {
            _grants.Setup(g => g.GetAsync(HeldId)).ThrowsAsync(new TimeoutException("redis"));

            await Hold(new ActionGrantSender(Sender(), HeldId));

            NoGrantMade();
        }
    }
}
