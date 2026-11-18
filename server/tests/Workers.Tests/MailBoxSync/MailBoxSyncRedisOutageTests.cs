using System.Diagnostics;
using FluentAssertions;
using Mail.DomainService.MailboxSync;
using Mail.DomainService.Mails.Strategies;
using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.Redis;

namespace Workers.Tests.MailBoxSyncHost;

/// <summary>A Redis container of its own, so pausing it does not disturb the other tests.</summary>
public sealed class MailBoxSyncOutageRedisFixture : IAsyncLifetime
{
    public RedisContainer Container { get; } = new RedisBuilder(MailBoxSyncRedisFixture.Image).Build();

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();
}

/// <summary>
/// Review rule (plan, Review Focus): when Redis is unavailable the mailbox pass is skipped and retried on the next
/// tick; it never runs unlocked. When Redis goes away during a pass, the pass stops before its lock can expire.
/// </summary>
[Collection(MailBoxSyncRedisCollection.Name)]
public sealed class MailBoxSyncRedisOutageTests(MailBoxSyncOutageRedisFixture redis) : IClassFixture<MailBoxSyncOutageRedisFixture>, IDisposable
{
    private static readonly TimeSpan LockTtl = TimeSpan.FromSeconds(3);

    private readonly MailboxSyncMongo _mongo = new();

    public void Dispose() => _mongo.Dispose();

    private MailBoxSyncPoller Poller(IInboundMailPoller inbound, Blocks.Distributed.IDistributedLock distributedLock) =>
        new(_mongo.Repository(), new InboundMailPollerRegistry([inbound]), distributedLock, _mongo.Index(),
            NullLogger<MailBoxSyncPoller>.Instance, MailBoxSyncTestData.Config());

    [Fact]
    public async Task Pass_is_skipped_when_nothing_listens_on_the_redis_port()
    {
        var tenant = MailboxSyncMongo.NewTenantId();
        _mongo.AddTenant(tenant, MailboxSyncMongo.Inbound("c1"), MailboxSyncMongo.Inbound("c2"));
        var inbound = new RecordingInboundPoller((_, _, _) => Task.CompletedTask);
        await using var replica = await RedisReplica.ConnectToClosedPortAsync();

        await Poller(inbound, replica.Lock).SyncAllTenantsAsync(CancellationToken.None);

        inbound.Started(tenant, "c1").Should().Be(0, "no mailbox is synced without its lock");
        inbound.Started(tenant, "c2").Should().Be(0);
    }

    [Fact]
    public async Task Pass_is_skipped_while_redis_is_paused_and_runs_again_once_it_is_back()
    {
        var tenant = MailboxSyncMongo.NewTenantId();
        _mongo.AddTenant(tenant, MailboxSyncMongo.Inbound("c1"));
        var inbound = new RecordingInboundPoller((_, _, _) => Task.CompletedTask);
        await using var replica = await RedisReplica.ConnectAsync(redis.Container.GetConnectionString());
        var poller = Poller(inbound, replica.Lock);

        await poller.SyncAllTenantsAsync(CancellationToken.None);
        inbound.Completed(tenant, "c1").Should().Be(1, "Redis is up");

        await redis.Container.PauseAsync();
        try
        {
            await poller.SyncAllTenantsAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
            inbound.Started(tenant, "c1").Should().Be(1, "the pass is skipped while Redis does not answer, never run unlocked");
        }
        finally
        {
            await redis.Container.UnpauseAsync();
        }

        // Liveness (loose): the next tick after Redis is back syncs the mailbox again.
        var synced = false;
        for (var attempt = 0; attempt < 20 && !synced; attempt++)
        {
            await poller.SyncAllTenantsAsync(CancellationToken.None);
            synced = inbound.Completed(tenant, "c1") == 2;
            if (!synced)
            {
                await Task.Delay(500);
            }
        }

        synced.Should().BeTrue();
    }

    [Fact]
    public async Task Pass_stops_before_its_lock_can_expire_when_redis_goes_away_mid_pass()
    {
        var tenant = MailboxSyncMongo.NewTenantId();
        _mongo.AddTenant(tenant, MailboxSyncMongo.Inbound("c1"));
        var clock = new Stopwatch();
        var stoppedAfter = TimeSpan.MaxValue;
        var inbound = new RecordingInboundPoller(async (_, _, ct) =>
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            finally
            {
                stoppedAfter = clock.Elapsed;
            }
        });
        await using var replica = await RedisReplica.ConnectAsync(redis.Container.GetConnectionString());
        var pass = Poller(inbound, replica.Lock).SyncAllTenantsAsync(CancellationToken.None);
        (await MailBoxSyncTestData.UntilAsync(() => inbound.Active(tenant, "c1") == 1, TimeSpan.FromSeconds(10))).Should().BeTrue();

        await redis.Container.PauseAsync();
        clock.Start();
        try
        {
            // The pass itself ends a little later: releasing the lock waits (bounded) for the paused Redis.
            await pass.WaitAsync(TimeSpan.FromSeconds(30));

            inbound.Cancelled(tenant, "c1").Should().Be(1);
            // The lock was last extended at most one extend interval (1 s) before the pause, so it may expire in
            // Redis 2 s after the pause at the earliest; the pass must be stopped by then (the extend call is bounded
            // by the time the lock has left). Slack for a 2 vCPU host.
            stoppedAfter.Should().BeLessThan(LockTtl + TimeSpan.FromSeconds(1));
        }
        finally
        {
            await redis.Container.UnpauseAsync();
        }
    }
}
