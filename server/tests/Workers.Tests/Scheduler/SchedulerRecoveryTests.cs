using System.Diagnostics;
using Blocks.Distributed;
using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Scheduler.DomainService.Consumers;
using Scheduler.DomainService.Events;
using Scheduler.DomainService.Services;

namespace Workers.Tests.SchedulerHost;

/// <summary>
/// Genesis acks a message even when its consumer throws, so a registry event that could not be applied is gone.
/// Two nets, on real Redis and Mongo: the consumer retries with backoff for about a minute, and one replica (leader
/// lease <c>scheduler:reconcile</c>) reconciles every schedule on an interval.
/// </summary>
[Collection(SchedulerCollection.Name)]
public sealed class SchedulerRecoveryTests(SchedulerRedisFixture redis)
{
    [Fact]
    public async Task The_consumer_retries_until_the_lock_is_free_and_then_applies()
    {
        using var world = new SchedulerWorld();
        var options = new ScheduleApplyOptions
        {
            LockTtl = TimeSpan.FromSeconds(3), LockWait = TimeSpan.FromSeconds(1), ConsumerRetryBudget = TimeSpan.FromSeconds(30),
        };
        await using var replica = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString, options);
        await using var other = await SchedulerReplica.ConnectAsync("b", world, redis.ConnectionString);
        var id = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;
        var held = await other.Lock.TryAcquireAsync(ScheduleJobRegistry.LockKey(world.TenantId, id), TimeSpan.FromSeconds(10), default);
        held.Should().NotBeNull();

        var consume = new ScheduleJobUpsertedConsumer(replica.Registry, Options.Create(options))
            .Consume(new ScheduleJobUpsertedEvent { ItemId = id, TenantId = world.TenantId });
        await Task.Delay(TimeSpan.FromSeconds(4)); // several lock waits of 1 s have failed by now
        consume.IsCompleted.Should().BeFalse("the consumer is still retrying");
        await held!.DisposeAsync();

        await consume.WaitAsync(TimeSpan.FromSeconds(30));
        SchedulerWorld.Jobs(replica.Storage).Keys.Should().Equal(world.JobId(id));
    }

    /// <summary>
    /// An upsert whose consumer gave up (lock held throughout its budget) is applied by the reconcile within one
    /// interval. Two replicas run the reconcile service; only the lease holder reconciles, never two at once.
    /// </summary>
    [Fact]
    public async Task After_a_lock_failure_the_leader_reconcile_applies_the_schedule_within_one_interval()
    {
        using var world = new SchedulerWorld();
        var options = new ScheduleApplyOptions
        {
            LockTtl = TimeSpan.FromSeconds(3), LockWait = TimeSpan.FromSeconds(1), ConsumerRetryBudget = TimeSpan.FromSeconds(2),
        };
        await using var a = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString, options);
        await using var b = await SchedulerReplica.ConnectAsync("b", world, redis.ConnectionString, options);
        var id = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;

        var held = await b.Lock.TryAcquireAsync(ScheduleJobRegistry.LockKey(world.TenantId, id), TimeSpan.FromSeconds(10), default);
        var consume = () => new ScheduleJobUpsertedConsumer(a.Registry, Options.Create(options))
            .Consume(new ScheduleJobUpsertedEvent { ItemId = id, TenantId = world.TenantId });
        await consume.Should().ThrowAsync<ScheduleLockUnavailableException>("the lock was held for the whole budget");
        await held!.DisposeAsync();
        SchedulerWorld.Jobs(a.Storage).Should().BeEmpty("the message is lost; Genesis acked it");

        var interval = TimeSpan.FromSeconds(4);
        var passes = new PassRecorder();
        using var reconcileA = Reconcile(a, interval, passes);
        using var reconcileB = Reconcile(b, interval, passes);
        var started = Stopwatch.StartNew();
        await reconcileA.StartAsync(CancellationToken.None);
        await reconcileB.StartAsync(CancellationToken.None);

        (await Poll.UntilAsync(() => SchedulerWorld.Jobs(a.Storage).ContainsKey(world.JobId(id)), TimeSpan.FromSeconds(30)))
            .Should().BeTrue();
        started.Elapsed.Should().BeLessThan(interval + TimeSpan.FromSeconds(8), "within one interval (plus taking the lease)");

        await Task.Delay(interval * 2); // a few more passes
        await reconcileA.StopAsync(CancellationToken.None);
        await reconcileB.StopAsync(CancellationToken.None);
        passes.MaxConcurrent.Should().Be(1, "only the lease holder reconciles");
        passes.Count.Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public void Reconcile_runs_every_five_minutes_by_default_under_its_lease()
    {
        new SchedulerReconcileOptions().Interval.Should().Be(TimeSpan.FromMinutes(5));
        SchedulerReconcileHostedService.LeaseName.Should().Be("scheduler:reconcile");
        new ScheduleApplyOptions().ConsumerRetryBudget.Should().Be(TimeSpan.FromMinutes(1));
    }

    private static SchedulerReconcileHostedService Reconcile(SchedulerReplica replica, TimeSpan interval, PassRecorder passes)
    {
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.CacheDatabase()).Returns(() => replica.Multiplexer.GetDatabase());
        // Lease ttl 6 s (at least 5 s on a 2-vCPU CI).
        var distributed = Options.Create(new DistributedOptions { LeaderLeaseTtl = TimeSpan.FromSeconds(6) });
        var locks = new RedisDistributedLock(cache.Object, distributed, NullLogger<RedisDistributedLock>.Instance);
        var lease = new RedisLeaderLease(locks, distributed, NullLogger<RedisLeaderLease>.Instance);
        return new SchedulerReconcileHostedService(
            new RecordingRegistry(replica.Registry, passes), lease,
            Options.Create(new SchedulerReconcileOptions { Interval = interval }), TimeProvider.System,
            NullLogger<SchedulerReconcileHostedService>.Instance);
    }

    private sealed class PassRecorder
    {
        private int _running;
        private int _max;
        private int _count;

        public int MaxConcurrent => Volatile.Read(ref _max);

        public int Count => Volatile.Read(ref _count);

        public IDisposable Enter()
        {
            var now = Interlocked.Increment(ref _running);
            Interlocked.Increment(ref _count);
            int max;
            while ((max = Volatile.Read(ref _max)) < now && Interlocked.CompareExchange(ref _max, now, max) != max)
            {
            }

            return new Exit(this);
        }

        private sealed class Exit(PassRecorder recorder) : IDisposable
        {
            public void Dispose() => Interlocked.Decrement(ref recorder._running);
        }
    }

    private sealed class RecordingRegistry(IScheduleJobRegistry inner, PassRecorder passes) : IScheduleJobRegistry
    {
        public Task ApplyScheduleAsync(string tenantId, string scheduleId, CancellationToken cancellationToken) =>
            inner.ApplyScheduleAsync(tenantId, scheduleId, cancellationToken);

        public Task ApplyManyAsync(IReadOnlyCollection<ScheduleRef> schedules, CancellationToken cancellationToken) =>
            inner.ApplyManyAsync(schedules, cancellationToken);

        public async Task RegisterAllAsync(CancellationToken cancellationToken)
        {
            using (passes.Enter())
            {
                await inner.RegisterAllAsync(cancellationToken);
            }
        }
    }
}
