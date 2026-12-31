using System.Diagnostics;
using Blocks.Distributed;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Monitor.DomainService.Shared.Entity;
using Monitor.Worker;
using Monitor.Worker.Consumers;
using StackExchange.Redis;

namespace Workers.Tests.MonitorHost;

/// <summary>
/// Design §9.2, Monitor.Worker: a Redis leader lease (Blocks.Distributed, as built in Phase 0); only the holder runs
/// <c>MonitorSchedulerService</c> and the health-check loop; a config change taken by any replica reaches the leader as
/// a Redis signal. All on a real Redis (Testcontainers), several replicas each with its own connection.
/// </summary>
[Collection(MonitorRedisCollection.Name)]
public sealed class MonitorLeaderServiceTests(MonitorRedisFixture redis)
{
    // 5 s or more (controller ruling for CI on 2 vCPU): "never two leaders" is asserted strictly, liveness with the
    // design bounds (2x ttl for failover), which leave seconds of slack at this ttl.
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(5);

    /// <summary>A fresh key prefix per test, so the lease and channel of one test never meet another's.</summary>
    private static DistributedOptions Options() => new() { LeaderLeaseTtl = Ttl, KeyPrefix = "t" + Guid.NewGuid().ToString("N")[..8] + ":" };

    [Fact]
    public void Lease_and_channel_names_are_the_designed_ones()
    {
        MonitorLeaderService.LeaseName.Should().Be("monitor:scheduler");
        MonitorLeaderService.ConfigChangedChannel.Should().Be("monitor:config-changed");
        // One definition, in Monitor.DomainService, shared by the worker and the Api.
        Monitor.DomainService.Shared.Utilities.MonitorConstants.ConfigChangedChannel.Should().Be("monitor:config-changed");
        MonitorLeaderService.ConfigChangedChannel.Should().Be(Monitor.DomainService.Shared.Utilities.MonitorConstants.ConfigChangedChannel);
    }

    [Fact]
    public async Task Only_the_leader_runs_the_scheduler_and_the_health_check_loop()
    {
        var options = Options();
        var timeline = new LoopTimeline();
        await using var a = await MonitorReplica.ConnectAsync("a", redis.ConnectionString, options, timeline);
        await using var b = await MonitorReplica.ConnectAsync("b", redis.ConnectionString, options, timeline);

        await a.Service.StartAsync(CancellationToken.None);
        await b.Service.StartAsync(CancellationToken.None);

        (await Poll.UntilAsync(() => a.RunsBothLoops || b.RunsBothLoops, Ttl * 3)).Should().BeTrue("one replica becomes leader");
        await Task.Delay(Ttl * 3); // several renewals

        var leader = a.RunsBothLoops ? a : b;
        var follower = leader == a ? b : a;
        leader.RunsBothLoops.Should().BeTrue("the leader keeps both loops while it renews");
        (follower.Scheduler.Starts + follower.HealthChecks.Starts).Should().Be(0, "the other replica runs neither loop");
        timeline.MaxConcurrentSchedulers.Should().Be(1);
        timeline.MaxConcurrentHealthLoops.Should().Be(1);

        // The lease is the designed key.
        var holder = await a.Multiplexer.GetDatabase().StringGetAsync(options.KeyPrefix + "lock:leader:" + MonitorLeaderService.LeaseName);
        holder.HasValue.Should().BeTrue();
    }

    [Fact]
    public async Task Killing_the_leader_moves_both_loops_to_the_other_within_two_ttl_and_never_overlaps()
    {
        var (timeline, a, contender) = await LeaderWithContenderAsync().ConfigureAwait(false);
        await using var b = contender;

        // The leader dies: its connection is gone, it never releases the lease.
        var clock = Stopwatch.StartNew();
        await a.Multiplexer.DisposeAsync();

        (await Poll.UntilAsync(() => b.RunsBothLoops, Ttl * 3)).Should().BeTrue("the other replica takes both loops");
        clock.Elapsed.Should().BeLessThan(Ttl * 2);

        // No double run: the old leader's loops had stopped before the new leader's started.
        var aSchedulerStop = timeline.LastStop("a:scheduler");
        var aHealthStop = timeline.LastStop("a:health");
        aSchedulerStop.Should().NotBeNull("the cut-off leader's work is cancelled");
        aHealthStop.Should().NotBeNull();
        timeline.FirstStart("b:scheduler").Should().BeGreaterThan(aSchedulerStop!.Value);
        timeline.FirstStart("b:health").Should().BeGreaterThan(aHealthStop!.Value);
        timeline.MaxConcurrentSchedulers.Should().Be(1);
        timeline.MaxConcurrentHealthLoops.Should().Be(1);

        await a.DisposeAsync();
    }

    /// <summary>
    /// Replica "a" leads and has renewed for a while with "b" contending. On a CPU-starved CI host a renewal can stall
    /// past ttl/3, and then "a" gives its term up by design (RedisLeaderLease) and "b" takes the lease before "a" is
    /// killed: such a run cannot show a failover from a dead leader, so it is set up again on a fresh lease. A lease
    /// that "b" took from a live, renewing "a" would do so every time and still fail here.
    /// </summary>
    private async Task<(LoopTimeline Timeline, MonitorReplica A, MonitorReplica B)> LeaderWithContenderAsync()
    {
        const int attempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            var options = Options();
            var timeline = new LoopTimeline();
            var a = await MonitorReplica.ConnectAsync("a", redis.ConnectionString, options, timeline).ConfigureAwait(false);
            var b = await MonitorReplica.ConnectAsync("b", redis.ConnectionString, options, timeline).ConfigureAwait(false);

            await a.Service.StartAsync(CancellationToken.None).ConfigureAwait(false);
            (await Poll.UntilAsync(() => a.RunsBothLoops, Ttl * 3).ConfigureAwait(false)).Should().BeTrue();
            await b.Service.StartAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.Delay(Ttl * 1.5).ConfigureAwait(false);
            if (b.Scheduler.Starts == 0 && a.RunsBothLoops)
            {
                return (timeline, a, b);
            }

            await a.DisposeAsync().ConfigureAwait(false);
            await b.DisposeAsync().ConfigureAwait(false);
            attempt.Should().BeLessThan(attempts, "the leader keeps renewing while the other replica contends");
        }
    }

    [Fact]
    public async Task A_config_change_on_the_non_leader_reloads_the_leader_within_one_second()
    {
        var options = Options();
        var timeline = new LoopTimeline();
        await using var a = await MonitorReplica.ConnectAsync("a", redis.ConnectionString, options, timeline);
        await using var b = await MonitorReplica.ConnectAsync("b", redis.ConnectionString, options, timeline);
        await a.Service.StartAsync(CancellationToken.None);
        (await Poll.UntilAsync(() => a.RunsBothLoops, Ttl * 3)).Should().BeTrue();
        await b.Service.StartAsync(CancellationToken.None);
        await Task.Delay(500); // the leader's subscription is in place
        a.Scheduler.Reloads.Clear();
        a.HealthChecks.Reloads.Clear();

        // The queue message lands on the replica that is not leader.
        var consumer = new MonitorConfigurationUpdateConsumer(b.Signal, NullLogger<MonitorConfigurationUpdateConsumer>.Instance);
        var sent = Stopwatch.GetTimestamp();
        await consumer.Consume(new MonitorConfigurationUpdateQueue { MonitorId = "m1" });

        (await Poll.UntilAsync(() => !a.Scheduler.Reloads.IsEmpty && !a.HealthChecks.Reloads.IsEmpty, TimeSpan.FromSeconds(1)))
            .Should().BeTrue("the leader reloads at once");
        Stopwatch.GetElapsedTime(sent, a.Scheduler.Reloads.First()).Should().BeLessThan(TimeSpan.FromSeconds(1));
        a.Reconciler.Calls.Should().NotBeEmpty("monitors inserted elsewhere get their people before the reload");
        a.Reconciler.Calls.First().Should().BeLessThan(a.Scheduler.Reloads.First());
        b.Scheduler.Reloads.Should().BeEmpty("only the leader reloads");
        b.Reconciler.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Nothing_runs_while_Redis_is_unreachable()
    {
        var timeline = new LoopTimeline();
        await using var down = await MonitorReplica.ConnectToClosedPortAsync("down", Options(), timeline);

        await down.Service.StartAsync(CancellationToken.None);
        await Task.Delay(Ttl * 2);

        (down.Scheduler.Starts + down.HealthChecks.Starts).Should().Be(0, "without the lease neither loop may run");
    }

    [Fact]
    public async Task Stopping_the_host_stops_both_loops_and_frees_the_lease()
    {
        var options = Options();
        var timeline = new LoopTimeline();
        await using var a = await MonitorReplica.ConnectAsync("a", redis.ConnectionString, options, timeline);
        await using var b = await MonitorReplica.ConnectAsync("b", redis.ConnectionString, options, timeline);
        await a.Service.StartAsync(CancellationToken.None);
        (await Poll.UntilAsync(() => a.RunsBothLoops, Ttl * 3)).Should().BeTrue();
        await b.Service.StartAsync(CancellationToken.None);

        await a.Service.StopAsync(CancellationToken.None);

        a.RunsBothLoops.Should().BeFalse();
        (await Poll.UntilAsync(() => b.RunsBothLoops, Ttl)).Should().BeTrue("a released lease is taken at the next try, not after expiry");
    }

    [Fact]
    public async Task A_loop_that_fails_gives_the_lease_up_and_both_loops_start_again()
    {
        var options = Options();
        var timeline = new LoopTimeline();
        await using var a = await MonitorReplica.ConnectAsync("a", redis.ConnectionString, options, timeline);
        var failing = new FailingOnceScheduler();
        // The retry delay is the service's own (injected), not a static other tests would see.
        using var service = new MonitorLeaderService(a.Lease, a.Signal, failing, a.HealthChecks, a.Reconciler, NullLogger<MonitorLeaderService>.Instance,
            retryDelay: TimeSpan.FromMilliseconds(200), checksRunInStandaloneMonitor: false);

        await service.StartAsync(CancellationToken.None);

        (await Poll.UntilAsync(() => failing.Starts >= 2 && a.HealthChecks.Running, Ttl * 4))
            .Should().BeTrue("after the scheduler failed, the term ends and a new one starts both loops");
        a.HealthChecks.Starts.Should().BeGreaterThanOrEqualTo(2, "the health loop was stopped with the failed scheduler and restarted");
        await service.StopAsync(CancellationToken.None);
    }

    private sealed class FailingOnceScheduler : Monitor.DomainService.Monitor.Services.IMonitorSchedulerService
    {
        public int Starts;

        public async Task StartAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref Starts) == 1)
            {
                await Task.Delay(100, cancellationToken);
                throw new InvalidOperationException("mongo down");
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        public Task LoadMonitorsFromDatabaseAsync() => Task.CompletedTask;
    }
}
