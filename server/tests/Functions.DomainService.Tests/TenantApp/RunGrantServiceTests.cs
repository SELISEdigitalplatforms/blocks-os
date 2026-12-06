using System.Security.Claims;
using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Monitor;
using Functions.DomainService.TenantApp.RunGrants;
using Functions.DomainService.TenantApp.Service;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// Run grants (old delegated retries): held with the caller's own token, one fresh token per later attempt through
    /// the service door, released when the run ends. Off by default; abuse cases refused.
    /// </summary>
    public sealed class RunGrantServiceTests
    {
        private const string Tenant = "TENANTA";
        private const string User = "u-1";
        private const string Run = "8b6f3c1e-2d4a-4f7b-9c1d-0e5a6b7c8d9e";
        private const string Function = "orders";
        private const string Service = "service-callback";
        private const string GrantId = "dg_0000000000000000000000000000000000000000000000000000000000000001";
        private const string MintedToken = "minted.access.token";

        private readonly Mock<IRunGrantStore> _store = new();
        private readonly Mock<IDelegationGrantStore> _grants = new();
        private readonly Mock<IRunGrantRedeemer> _redeemer = new();
        private readonly Mock<IFunctionAppAuditWriter> _audit = new();
        private readonly Mock<IServiceCallerAuthenticator> _auth = new();
        private readonly FunctionAppOptions _options = new() { RunGrants = { Enabled = true } };
        private readonly DateTimeOffset _now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

        public RunGrantServiceTests()
        {
            _grants.Setup(g => g.CreateAsync(It.IsAny<BlocksContext>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan?>())).ReturnsAsync(GrantId);
            _auth.Setup(a => a.RequireCallback(It.Is<string?>(t => t != Service))).Throws(FunctionAppException.Unauthorized());
        }

        private RunGrantService Grants()
        {
            var clock = new Mock<TimeProvider>();
            clock.Setup(c => c.GetUtcNow()).Returns(_now);
            return new RunGrantService(Options.Create(_options), new RunGrantParts(_store.Object, _grants.Object, _redeemer.Object, _audit.Object),
                _auth.Object, NullLogger<RunGrantService>.Instance, clock.Object);
        }

        private static BlocksContext Caller(string userId = User) => TestBlocksContext.Create(Tenant, userId)!;

        private static readonly RunGrantCallerVersion Version = new("3", "stamp");

        private static RunGrantHoldRequest Hold(int? maxAttempts = 3) => new(Run, Function, maxAttempts);

        private static RunGrantTokenRequest TokenAsk(int attempt = 2) => new(Tenant, Run, Function, attempt, "fn-pod-1");

        private static async Task<int> StatusOf(Func<Task> act) => (await act.Should().ThrowAsync<FunctionAppException>()).Which.StatusCode;

        // ---- hold -------------------------------------------------------------------------------------------------

        [Fact]
        public void RunGrants_AreOnByDefault()
        {
            Assert.True(new FunctionAppOptions.RunGrantOptions().Enabled);
        }

        [Fact]
        public async Task Hold_WhenSwitchedOff_503_AndMakesNoGrant()
        {
            _options.RunGrants = new FunctionAppOptions.RunGrantOptions { Enabled = false };

            (await StatusOf(() => Grants().HoldAsync(Caller(), Version, Hold()))).Should().Be(503);
            _grants.Verify(g => g.CreateAsync(It.IsAny<BlocksContext>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan?>()), Times.Never);
        }

        [Fact]
        public async Task Hold_MakesAGrantOfTheCallerForTwoHours_InTheCallersOwnTenant_AndAuditsIt()
        {
            _store.Setup(s => s.HoldAsync(It.IsAny<RunGrantRecord>(), It.IsAny<RunGrantCaps>(), _now)).ReturnsAsync(RunGrantHoldOutcome.Held);
            var caller = Caller();

            var view = await Grants().HoldAsync(caller, Version, Hold());

            view.Should().Be(new RunGrantHeldView(Run, _now.AddHours(2)));
            _grants.Verify(g => g.CreateAsync(caller, "3", "stamp", TimeSpan.FromHours(2)), Times.Once);
            _store.Verify(s => s.HoldAsync(new RunGrantRecord(Tenant, Run, Function, User, GrantId, 3, _now.AddHours(2)), new RunGrantCaps(2000, 200), _now), Times.Once);
            _audit.Verify(a => a.WriteAsync(Tenant, "runGrant.hold", User, It.Is<IReadOnlyDictionary<string, string>>(d => d["runId"] == Run && !d.Values.Contains(GrantId)), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Hold_NeverLivesLongerThanTwoHours_WhateverTheSetting()
        {
            _options.RunGrants.Minutes = 600;
            _store.Setup(s => s.HoldAsync(It.IsAny<RunGrantRecord>(), It.IsAny<RunGrantCaps>(), _now)).ReturnsAsync(RunGrantHoldOutcome.Held);

            (await Grants().HoldAsync(Caller(), Version, Hold())).ExpiresAt.Should().Be(_now.AddHours(2));
        }

        [Theory]
        [InlineData(null, "stamp")]
        [InlineData("3", "")]
        public async Task Hold_WithoutVersionMaterial_Is400_BecauseIamCouldNeverRedeemIt(string? tokenVersion, string securityStamp)
        {
            (await StatusOf(() => Grants().HoldAsync(Caller(), new RunGrantCallerVersion(tokenVersion, securityStamp), Hold()))).Should().Be(400);
            _grants.Verify(g => g.CreateAsync(It.IsAny<BlocksContext>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan?>()), Times.Never);
        }

        [Fact]
        public async Task Hold_ForACallerWithoutUser_LikeAClientCredential_Is400()
        {
            (await StatusOf(() => Grants().HoldAsync(Caller(userId: string.Empty), Version, Hold()))).Should().Be(400);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(11)]
        [InlineData(null)]
        public async Task Hold_AttemptsOutsideTwoToTen_Is400(int? maxAttempts)
        {
            (await StatusOf(() => Grants().HoldAsync(Caller(), Version, Hold(maxAttempts)))).Should().Be(400);
        }

        [Theory]
        [InlineData("../other", Function)]
        [InlineData(Run, "Orders Function")]
        public async Task Hold_WithABadRunOrFunctionId_Is400(string runId, string functionId)
        {
            (await StatusOf(() => Grants().HoldAsync(Caller(), Version, new RunGrantHoldRequest(runId, functionId, 3)))).Should().Be(400);
        }

        [Theory]
        [InlineData(RunGrantHoldOutcome.TenantFull, 429)]
        [InlineData(RunGrantHoldOutcome.UserFull, 429)]
        [InlineData(RunGrantHoldOutcome.AlreadyHeld, 409)]
        public async Task Hold_Refused_DeletesTheGenesisGrantItJustMade(RunGrantHoldOutcome outcome, int status)
        {
            _store.Setup(s => s.HoldAsync(It.IsAny<RunGrantRecord>(), It.IsAny<RunGrantCaps>(), _now)).ReturnsAsync(outcome);

            (await StatusOf(() => Grants().HoldAsync(Caller(), Version, Hold()))).Should().Be(status);
            _grants.Verify(g => g.DeleteAsync(GrantId), Times.Once);
            _audit.Verify(a => a.WriteAsync(It.IsAny<string>(), "runGrant.hold", It.IsAny<string?>(), It.IsAny<IReadOnlyDictionary<string, string>?>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Hold_WhenTheStoreIsDown_DeletesTheGenesisGrant_AndFails()
        {
            _store.Setup(s => s.HoldAsync(It.IsAny<RunGrantRecord>(), It.IsAny<RunGrantCaps>(), _now)).ThrowsAsync(new TimeoutException());

            await FluentActions.Awaiting(() => Grants().HoldAsync(Caller(), Version, Hold())).Should().ThrowAsync<TimeoutException>();
            _grants.Verify(g => g.DeleteAsync(GrantId), Times.Once);
        }

        // ---- token ------------------------------------------------------------------------------------------------

        [Fact]
        public async Task Token_WithoutTheServiceToken_Is401_AndTouchesNoGrant()
        {
            (await StatusOf(() => Grants().TokenAsync("pod-made-up", TokenAsk()))).Should().Be(401);
            _store.Verify(s => s.TakeAttemptAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<DateTimeOffset>()), Times.Never);
        }

        [Fact]
        public async Task Token_WhenSwitchedOff_503()
        {
            _options.RunGrants = new FunctionAppOptions.RunGrantOptions { Enabled = false };

            (await StatusOf(() => Grants().TokenAsync(Service, TokenAsk()))).Should().Be(503);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(11)]
        public async Task Token_ForAnAttemptOutsideOneToTen_Is400(int attempt)
        {
            (await StatusOf(() => Grants().TokenAsync(Service, TokenAsk(attempt)))).Should().Be(400);
            _store.Verify(s => s.TakeAttemptAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<DateTimeOffset>()), Times.Never);
        }

        [Fact]
        public async Task Token_ForAttemptOne_IsAskedOfTheStore_WhichServesItOnlyForAnActionRunsGrant()
        {
            _store.Setup(s => s.TakeAttemptAsync(Tenant, Run, Function, 1, _now)).ReturnsAsync(new RunGrantTake(RunGrantTakeOutcome.AttemptUsed, null));

            (await StatusOf(() => Grants().TokenAsync(Service, TokenAsk(attempt: 1)))).Should().Be(409, "an HTTP run's grant counts attempt 1 as served");
            _redeemer.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Hold_OfAnActionRunsId_Is400_SoCodeCannotTakeTheRunAndGiveItAnotherUsersToken()
        {
            var actionRunId = ActionRunIds.Of("evt-1", Function);

            (await StatusOf(() => Grants().HoldAsync(Caller(), Version, new RunGrantHoldRequest(actionRunId, Function, 3)))).Should().Be(400);
            (await StatusOf(() => Grants().HoldAsync(Caller(), Version, new RunGrantHoldRequest(actionRunId.ToUpperInvariant(), Function, 3)))).Should().Be(400);
            _grants.Verify(g => g.CreateAsync(It.IsAny<BlocksContext>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan?>()), Times.Never);
        }

        [Fact]
        public async Task Hold_ByAnHttpRun_StoresAGrantThatServesAttemptTwoOn()
        {
            RunGrantRecord? stored = null;
            _store.Setup(s => s.HoldAsync(It.IsAny<RunGrantRecord>(), It.IsAny<RunGrantCaps>(), _now)).Callback<RunGrantRecord, RunGrantCaps, DateTimeOffset>((r, _, _) => stored = r).ReturnsAsync(RunGrantHoldOutcome.Held);

            await Grants().HoldAsync(Caller(), Version, Hold());

            stored!.FirstAttempt.Should().Be(2);
        }

        [Fact]
        public async Task Token_RedeemsTheGrantOfThatTenantAndRun_ForThatAttempt_AndAuditsTheIssue()
        {
            _store.Setup(s => s.TakeAttemptAsync(Tenant, Run, Function, 2, _now)).ReturnsAsync(new RunGrantTake(RunGrantTakeOutcome.Taken, GrantId));
            _redeemer.Setup(r => r.RedeemAsync(Tenant, GrantId, It.IsAny<CancellationToken>())).ReturnsAsync(MintedToken);

            (await Grants().TokenAsync(Service, TokenAsk())).Should().Be(new RunGrantTokenView(MintedToken));
            _audit.Verify(a => a.WriteAsync(Tenant, "runGrant.token", "service", It.Is<IReadOnlyDictionary<string, string>>(d =>
                d["issued"] == "true" && d["attempt"] == "2" && d["pod"] == "fn-pod-1" && !d.Values.Contains(MintedToken) && !d.Values.Contains(GrantId)), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Theory]
        [InlineData(RunGrantTakeOutcome.NotFound, 404)] // another tenant's run, another function's, an ended or expired one
        [InlineData(RunGrantTakeOutcome.AttemptUsed, 409)] // replay, or a concurrent retry that lost
        [InlineData(RunGrantTakeOutcome.OverMaxAttempts, 409)]
        public async Task Token_Refused_IsAudited_AndNeverRedeems(RunGrantTakeOutcome outcome, int status)
        {
            _store.Setup(s => s.TakeAttemptAsync(Tenant, Run, Function, 2, _now)).ReturnsAsync(new RunGrantTake(outcome, null));

            (await StatusOf(() => Grants().TokenAsync(Service, TokenAsk()))).Should().Be(status);
            _redeemer.Verify(r => r.RedeemAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
            _audit.Verify(a => a.WriteAsync(Tenant, "runGrant.token", "service", It.Is<IReadOnlyDictionary<string, string>>(d => d["refused"] == outcome.ToString()), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Token_WhenIamRefusesTheUser_Is503_AndAuditedAsNotIssued()
        {
            // IAM refuses an inactive user, a changed token version or security stamp, an ended impersonation session.
            _store.Setup(s => s.TakeAttemptAsync(Tenant, Run, Function, 2, _now)).ReturnsAsync(new RunGrantTake(RunGrantTakeOutcome.Taken, GrantId));
            _redeemer.Setup(r => r.RedeemAsync(Tenant, GrantId, It.IsAny<CancellationToken>())).ReturnsAsync((string?)null);

            (await StatusOf(() => Grants().TokenAsync(Service, TokenAsk()))).Should().Be(503);
            _audit.Verify(a => a.WriteAsync(Tenant, "runGrant.token", "service", It.Is<IReadOnlyDictionary<string, string>>(d => d["issued"] == "false"), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Token_WithABadTenantId_Is400()
        {
            (await StatusOf(() => Grants().TokenAsync(Service, TokenAsk() with { TenantId = "a:b" }))).Should().Be(400);
        }

        // ---- release ----------------------------------------------------------------------------------------------

        [Fact]
        public async Task Release_DeletesTheGenesisGrant_AndAudits_EvenWhenSwitchedOff()
        {
            _options.RunGrants = new FunctionAppOptions.RunGrantOptions { Enabled = false };
            _store.Setup(s => s.ReleaseAsync(Tenant, Run, Function)).ReturnsAsync(GrantId);

            await Grants().ReleaseAsync(Service, new RunGrantReleaseRequest(Tenant, Run, Function, "fn-pod-1"));

            _grants.Verify(g => g.DeleteAsync(GrantId), Times.Once);
            _audit.Verify(a => a.WriteAsync(Tenant, "runGrant.release", "service", It.IsAny<IReadOnlyDictionary<string, string>>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Release_OfARunWithoutGrant_DoesNothing()
        {
            await Grants().ReleaseAsync(Service, new RunGrantReleaseRequest(Tenant, Run, Function, null));

            _grants.Verify(g => g.DeleteAsync(It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task Release_WithoutTheServiceToken_Is401()
        {
            (await StatusOf(() => Grants().ReleaseAsync(null, new RunGrantReleaseRequest(Tenant, Run, Function, null)))).Should().Be(401);
            _store.Verify(s => s.ReleaseAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        // ---- caller version ---------------------------------------------------------------------------------------

        [Fact]
        public void CallerVersion_IsReadOnlyFromTheCallersOwnToken()
        {
            var identity = new ClaimsIdentity([new Claim(BlocksContext.USER_ID_CLAIM, "someone-else"), new Claim("token_version", "3"), new Claim("security_stamp", "s")], "Bearer");

            RunGrantCallerVersion.From(new ClaimsPrincipal(identity), Caller()).Should().Be(new RunGrantCallerVersion(null, null));
        }
    }
}
