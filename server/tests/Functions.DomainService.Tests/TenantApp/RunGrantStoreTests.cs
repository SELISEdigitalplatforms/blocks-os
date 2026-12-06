using Blocks.Genesis;
using FluentAssertions;
using Functions.DomainService.TenantApp.RunGrants;
using Moq;
using StackExchange.Redis;
using Testcontainers.Redis;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>One Redis container for the run grant store tests.</summary>
    public sealed class RunGrantRedisFixture : IAsyncLifetime
    {
        private readonly RedisContainer _container = new RedisBuilder("redis:7.4-alpine").Build();

        public ConnectionMultiplexer Redis { get; private set; } = null!;

        public async Task InitializeAsync()
        {
            await _container.StartAsync();
            Redis = await ConnectionMultiplexer.ConnectAsync(_container.GetConnectionString());
        }

        public async Task DisposeAsync()
        {
            await Redis.DisposeAsync();
            await _container.DisposeAsync();
        }
    }

    /// <summary>
    /// The Redis scripts of run grants against a real Redis: one token per attempt in rising order (replay and
    /// concurrent retries), tenant and function binding, the 2 hour end, the per-project and per-user caps, release.
    /// </summary>
    public sealed class RunGrantStoreTests(RunGrantRedisFixture redis) : IClassFixture<RunGrantRedisFixture>
    {
        private const string Function = "orders";
        private static readonly DateTimeOffset Now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
        private static readonly RunGrantCaps Wide = new(100, 100);

        // Each test uses its own tenant, so tests never see each other's keys.
        private readonly string _tenant = "T" + Guid.NewGuid().ToString("N")[..12];

        private RedisRunGrantStore Store()
        {
            var cache = new Mock<ICacheClient>();
            cache.Setup(c => c.CacheDatabase()).Returns(() => redis.Redis.GetDatabase());
            return new RedisRunGrantStore(cache.Object);
        }

        private RunGrantRecord Record(string runId, string user = "u-1", int maxAttempts = 3, string? tenant = null)
            => new(tenant ?? _tenant, runId, Function, user, "dg_" + runId, maxAttempts, Now.AddHours(2));

        [Fact]
        public async Task EachAttemptGetsTheGrantOnce_InRisingOrderOnly()
        {
            var store = Store();
            (await store.HoldAsync(Record("r1"), Wide, Now)).Should().Be(RunGrantHoldOutcome.Held);

            (await store.TakeAttemptAsync(_tenant, "r1", Function, 2, Now)).Should().Be(new RunGrantTake(RunGrantTakeOutcome.Taken, "dg_r1"));
            (await store.TakeAttemptAsync(_tenant, "r1", Function, 2, Now)).Outcome.Should().Be(RunGrantTakeOutcome.AttemptUsed, "a replay of an attempt");
            (await store.TakeAttemptAsync(_tenant, "r1", Function, 1, Now)).Outcome.Should().Be(RunGrantTakeOutcome.AttemptUsed, "attempt 1 runs with the caller's own token");
            (await store.TakeAttemptAsync(_tenant, "r1", Function, 3, Now)).Outcome.Should().Be(RunGrantTakeOutcome.Taken);
            (await store.TakeAttemptAsync(_tenant, "r1", Function, 4, Now)).Outcome.Should().Be(RunGrantTakeOutcome.OverMaxAttempts);
        }

        [Fact]
        public async Task AnActionRunsGrant_ServesAttemptOneToo_OnceEach_InRisingOrder()
        {
            var store = Store();
            (await store.HoldAsync(Record("a1", maxAttempts: 2) with { FirstAttempt = 1 }, Wide, Now)).Should().Be(RunGrantHoldOutcome.Held);

            (await store.TakeAttemptAsync(_tenant, "a1", Function, 1, Now)).Should().Be(new RunGrantTake(RunGrantTakeOutcome.Taken, "dg_a1"));
            (await store.TakeAttemptAsync(_tenant, "a1", Function, 1, Now)).Outcome.Should().Be(RunGrantTakeOutcome.AttemptUsed, "a replay of attempt 1");
            (await store.TakeAttemptAsync(_tenant, "a1", Function, 2, Now)).Outcome.Should().Be(RunGrantTakeOutcome.Taken);
            (await store.TakeAttemptAsync(_tenant, "a1", Function, 3, Now)).Outcome.Should().Be(RunGrantTakeOutcome.OverMaxAttempts);
        }

        [Fact]
        public async Task ConcurrentFirstAttemptsOfAnActionRun_OnlyOneWins()
        {
            var store = Store();
            await store.HoldAsync(Record("a1") with { FirstAttempt = 1 }, Wide, Now);

            var takes = await Task.WhenAll(Enumerable.Range(0, 25).Select(_ => store.TakeAttemptAsync(_tenant, "a1", Function, 1, Now)));

            takes.Count(t => t.Outcome == RunGrantTakeOutcome.Taken).Should().Be(1);
        }

        [Fact]
        public async Task ConcurrentRetriesOfOneAttempt_OnlyOneWins()
        {
            var store = Store();
            await store.HoldAsync(Record("r1"), Wide, Now);

            var takes = await Task.WhenAll(Enumerable.Range(0, 25).Select(_ => store.TakeAttemptAsync(_tenant, "r1", Function, 2, Now)));

            takes.Count(t => t.Outcome == RunGrantTakeOutcome.Taken).Should().Be(1);
        }

        [Fact]
        public async Task AnotherTenantsOrAnotherFunctionsAsk_FindsNothing()
        {
            var store = Store();
            await store.HoldAsync(Record("r1"), Wide, Now);

            (await store.TakeAttemptAsync("OTHER" + _tenant, "r1", Function, 2, Now)).Should().Be(new RunGrantTake(RunGrantTakeOutcome.NotFound, null));
            (await store.TakeAttemptAsync(_tenant, "r1", "billing", 2, Now)).Outcome.Should().Be(RunGrantTakeOutcome.NotFound);
            (await store.TakeAttemptAsync(_tenant, "r1", Function, 2, Now)).Outcome.Should().Be(RunGrantTakeOutcome.Taken, "the refused asks used up nothing");
        }

        [Fact]
        public async Task AfterTwoHours_TheGrantIsGone_AndRedisDropsTheKeyByItself()
        {
            var store = Store();
            await store.HoldAsync(Record("r1"), Wide, Now);

            (await store.TakeAttemptAsync(_tenant, "r1", Function, 2, Now.AddHours(2))).Outcome.Should().Be(RunGrantTakeOutcome.NotFound);
            var ttl = await redis.Redis.GetDatabase().KeyTimeToLiveAsync(RedisRunGrantStore.RunKey(_tenant, "r1"));
            ttl.Should().NotBeNull().And.BeLessThanOrEqualTo(TimeSpan.FromHours(2));
        }

        [Fact]
        public async Task ASecondHoldOfTheSameRun_IsRefused_AndKeepsTheFirst()
        {
            var store = Store();
            await store.HoldAsync(Record("r1"), Wide, Now);

            (await store.HoldAsync(Record("r1", user: "u-2") with { GrantId = "dg_other" }, Wide, Now)).Should().Be(RunGrantHoldOutcome.AlreadyHeld);
            (await store.TakeAttemptAsync(_tenant, "r1", Function, 2, Now)).GrantId.Should().Be("dg_r1");
        }

        [Fact]
        public async Task TheProjectCap_RefusesFlooding_ExpiredGrantsDoNotCount()
        {
            var store = Store();
            var caps = new RunGrantCaps(MaxPerTenant: 2, MaxPerUser: 100);
            await store.HoldAsync(Record("old") with { ExpiresAt = Now.AddMinutes(-1) }, caps, Now.AddMinutes(-121));
            await store.HoldAsync(Record("r1", user: "a"), caps, Now);
            await store.HoldAsync(Record("r2", user: "b"), caps, Now);

            (await store.HoldAsync(Record("r3", user: "c"), caps, Now)).Should().Be(RunGrantHoldOutcome.TenantFull);
        }

        [Fact]
        public async Task TheUserCap_StopsOneUserUsingUpTheProjectsShare()
        {
            var store = Store();
            var caps = new RunGrantCaps(MaxPerTenant: 100, MaxPerUser: 1);
            await store.HoldAsync(Record("r1", user: "a"), caps, Now);

            (await store.HoldAsync(Record("r2", user: "a"), caps, Now)).Should().Be(RunGrantHoldOutcome.UserFull);
            (await store.HoldAsync(Record("r3", user: "b"), caps, Now)).Should().Be(RunGrantHoldOutcome.Held);
        }

        [Fact]
        public async Task Release_RemovesTheGrant_AndFreesItsPlaceInBothCaps()
        {
            var store = Store();
            var caps = new RunGrantCaps(MaxPerTenant: 1, MaxPerUser: 1);
            await store.HoldAsync(Record("r1"), caps, Now);

            (await store.ReleaseAsync(_tenant, "r1", Function)).Should().Be("dg_r1");
            (await store.TakeAttemptAsync(_tenant, "r1", Function, 2, Now)).Outcome.Should().Be(RunGrantTakeOutcome.NotFound, "an ended run gets no token");
            (await store.HoldAsync(Record("r2"), caps, Now)).Should().Be(RunGrantHoldOutcome.Held);
            (await store.ReleaseAsync(_tenant, "r1", Function)).Should().BeNull("a second release finds nothing");
        }

        [Fact]
        public async Task Release_ByAnotherFunction_LeavesTheGrant()
        {
            var store = Store();
            await store.HoldAsync(Record("r1"), Wide, Now);

            (await store.ReleaseAsync(_tenant, "r1", "billing")).Should().BeNull();
            (await store.TakeAttemptAsync(_tenant, "r1", Function, 2, Now)).Outcome.Should().Be(RunGrantTakeOutcome.Taken);
        }
    }
}
