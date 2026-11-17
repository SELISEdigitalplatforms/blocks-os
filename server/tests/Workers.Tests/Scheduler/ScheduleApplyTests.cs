using FluentAssertions;
using Scheduler.DomainService.Consumers;
using Scheduler.DomainService.Events;
using Scheduler.DomainService.Services;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Workers.Tests.SchedulerHost;

/// <summary>
/// Design §9.2: every apply (upsert, delete, reseed) takes the per-schedule Redis lock
/// <c>scheduler:schedule:{tenantId}:{scheduleId}</c>, re-reads the schedule and then adds or removes its recurring job.
/// Real Redis (Testcontainers) and real Mongo (EphemeralMongo, Hangfire.Mongo), two replicas each with its own
/// connections.
/// </summary>
[Collection(SchedulerCollection.Name)]
public sealed class ScheduleApplyTests(SchedulerRedisFixture redis)
{
    [Fact]
    public void Lock_key_and_job_id_formats()
    {
        ScheduleJobRegistry.LockKey("tenant-1", "s-1").Should().Be("scheduler:schedule:tenant-1:s-1");
        ScheduleJobRegistry.RecurringJobId("s-1", "tenant-1").Should().Be("s-1-tenant-1", "the recurring job id format is unchanged");
    }

    [Fact]
    public async Task Apply_waits_for_the_schedule_lock_held_elsewhere()
    {
        using var world = new SchedulerWorld();
        await using var replica = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString);
        await using var other = await SchedulerReplica.ConnectAsync("b", world, redis.ConnectionString);
        var id = SchedulerWorld.NewScheduleId();
        world.Save(SchedulerWorld.Workflow(id));

        var held = await other.Lock.TryAcquireAsync(ScheduleJobRegistry.LockKey(world.TenantId, id), TimeSpan.FromSeconds(10), default);
        held.Should().NotBeNull();

        var apply = replica.Registry.ApplyScheduleAsync(world.TenantId, id, CancellationToken.None);
        await Task.Delay(TimeSpan.FromSeconds(1.5));

        apply.IsCompleted.Should().BeFalse("the lock is held by another replica");
        SchedulerWorld.Jobs(replica.Storage).Should().BeEmpty("nothing is applied without the lock");

        await held!.DisposeAsync();
        await apply.WaitAsync(TimeSpan.FromSeconds(15));
        SchedulerWorld.Jobs(replica.Storage).Keys.Should().Equal(world.JobId(id));
    }

    [Fact]
    public async Task A_delete_racing_an_upsert_never_leaves_a_stale_job()
    {
        using var world = new SchedulerWorld();
        var gated = new GatedRepository(world.NewRepository());
        await using var upserter = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString, repository: gated);
        await using var deleter = await SchedulerReplica.ConnectAsync("b", world, redis.ConnectionString);
        var id = SchedulerWorld.NewScheduleId();
        world.Save(SchedulerWorld.Workflow(id));

        // Replica a has read "active" and holds the lock; then the schedule is deleted and replica b applies.
        gated.Arm();
        var upsert = upserter.Registry.ApplyScheduleAsync(world.TenantId, id, CancellationToken.None);
        await gated.ReadDone.Task.WaitAsync(TimeSpan.FromSeconds(15));
        (await upserter.Multiplexer.GetDatabase().KeyExistsAsync("blocks:lock:" + ScheduleJobRegistry.LockKey(world.TenantId, id)))
            .Should().BeTrue("the apply holds the Redis lock while it reads and writes");

        world.Delete(id);
        var delete = deleter.Registry.ApplyScheduleAsync(world.TenantId, id, CancellationToken.None);
        await Task.Delay(TimeSpan.FromSeconds(1));
        delete.IsCompleted.Should().BeFalse("the delete waits for the upsert's lock");

        gated.Release();
        await Task.WhenAll(upsert, delete).WaitAsync(TimeSpan.FromSeconds(20));

        SchedulerWorld.Jobs(upserter.Storage).Should().BeEmpty("the delete re-read the schedule after the upsert wrote");
    }

    [Fact]
    public async Task An_apply_that_lost_its_lock_before_writing_writes_nothing()
    {
        using var world = new SchedulerWorld();
        var gated = new GatedRepository(world.NewRepository());
        // Lock ttl 3 s; the gate holds the read for longer, so the lock expires and replica b takes it.
        await using var slow = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString, repository: gated);
        await using var fast = await SchedulerReplica.ConnectAsync("b", world, redis.ConnectionString);
        var id = SchedulerWorld.NewScheduleId();
        world.Save(SchedulerWorld.Workflow(id));

        gated.Arm();
        var stale = slow.Registry.ApplyScheduleAsync(world.TenantId, id, CancellationToken.None);
        await gated.ReadDone.Task.WaitAsync(TimeSpan.FromSeconds(15));

        world.Delete(id);
        world.SeedJob(fast.Storage, id); // a job left from earlier, which b's apply must remove
        await Task.Delay(SchedulerReplica.FastOptions().LockTtl + TimeSpan.FromSeconds(1));
        await fast.Registry.ApplyScheduleAsync(world.TenantId, id, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
        SchedulerWorld.Jobs(fast.Storage).Should().BeEmpty();

        gated.Release();
        var act = () => stale.WaitAsync(TimeSpan.FromSeconds(20));
        await act.Should().ThrowAsync<ScheduleLockUnavailableException>("its read is stale and its lock is gone");
        SchedulerWorld.Jobs(fast.Storage).Should().BeEmpty("the stale 'active' read was never written");
    }

    /// <summary>
    /// Redis down: nothing is applied unlocked. The consumer retries with backoff for its budget, then gives up (Genesis
    /// acks the message anyway, so the periodic reconcile is what brings the schedule in later; see
    /// SchedulerRecoveryTests). A reseed fails and is retried by its hosted service.
    /// </summary>
    [Fact]
    public async Task Redis_down_applies_nothing_and_the_consumer_gives_up_after_retrying_for_its_budget()
    {
        using var world = new SchedulerWorld();
        var fastFail = new ScheduleApplyOptions
        {
            LockTtl = TimeSpan.FromSeconds(3), LockWait = TimeSpan.FromSeconds(1), ConsumerRetryBudget = TimeSpan.FromSeconds(5),
        };
        await using var replica = await SchedulerReplica.ConnectToClosedPortAsync("a", world, fastFail);
        var active = SchedulerWorld.NewScheduleId();
        var gone = SchedulerWorld.NewScheduleId();
        world.Save(SchedulerWorld.Workflow(active));
        world.SeedJob(replica.Storage, gone);

        var upsert = () => new ScheduleJobUpsertedConsumer(replica.Registry, Options.Create(fastFail))
            .Consume(new ScheduleJobUpsertedEvent { ItemId = active, TenantId = world.TenantId });
        var delete = () => new ScheduleJobDeletedConsumer(replica.Registry, Options.Create(fastFail))
            .Consume(new ScheduleJobDeletedEvent { ItemId = gone, TenantId = world.TenantId });
        var reseed = () => replica.Registry.RegisterAllAsync(CancellationToken.None);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await upsert.Should().ThrowAsync<ScheduleLockUnavailableException>();
        clock.Elapsed.Should().BeGreaterThan(TimeSpan.FromSeconds(4), "the consumer retried for its budget before giving up");
        await delete.Should().ThrowAsync<ScheduleLockUnavailableException>();
        await reseed.Should().ThrowAsync<Exception>("a reseed that could not apply every schedule fails and is retried");

        SchedulerWorld.Jobs(replica.Storage).Keys.Should().Equal([world.JobId(gone)], "nothing ran unlocked: no add, no remove");
    }

    [Fact]
    public async Task Reseed_removes_jobs_whose_schedule_is_gone_or_inactive()
    {
        using var world = new SchedulerWorld();
        await using var replica = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString);
        var active = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId(), cron: "0 9 * * *")).ItemId;
        var fresh = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId(), cron: "30 6 * * 1")).ItemId;
        var inactive = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId(), active: false)).ItemId;
        var gone = SchedulerWorld.NewScheduleId();
        world.SeedJob(replica.Storage, active, cron: "0 1 * * *");
        world.SeedJob(replica.Storage, inactive);
        world.SeedJob(replica.Storage, gone);

        await replica.Registry.RegisterAllAsync(CancellationToken.None);

        var jobs = SchedulerWorld.Jobs(replica.Storage);
        jobs.Keys.Should().BeEquivalentTo([world.JobId(active), world.JobId(fresh)]);
        jobs[world.JobId(active)].Cron.Should().Be("0 9 * * *", "the stored schedule wins over the job left in storage");
        jobs[world.JobId(fresh)].Cron.Should().Be("30 6 * * 1");
    }

    public static TheoryData<string, string, string> Orders()
    {
        var data = new TheoryData<string, string, string>();
        string[] ops = ["upsert", "delete", "reseed"];
        foreach (var a in ops)
            foreach (var b in ops.Where(x => x != a))
                foreach (var c in ops.Where(x => x != a && x != b))
                    data.Add(a, b, c);
        return data;
    }

    /// <summary>
    /// Every schedule gets an upsert message, a delete message and a reseed, applied in the given order, half on each
    /// replica; the same three are then applied again all at once. Either way the jobs are exactly the active
    /// schedules, with their stored cron and zone.
    /// </summary>
    [Theory]
    [MemberData(nameof(Orders))]
    public async Task Upsert_delete_and_reseed_in_any_order_leave_exactly_the_active_schedules(string first, string second, string third)
    {
        using var world = new SchedulerWorld();
        await using var a = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString);
        await using var b = await SchedulerReplica.ConnectAsync("b", world, redis.ConnectionString);

        var active = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId(), cron: "0 9 * * *", timeZone: "Asia/Dhaka")).ItemId;
        var changed = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId(), cron: "15 * * * *")).ItemId;
        var inactive = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId(), active: false)).ItemId;
        var deleted = SchedulerWorld.NewScheduleId();
        world.SeedJob(a.Storage, changed, cron: "0 1 * * *");
        world.SeedJob(a.Storage, inactive);
        world.SeedJob(a.Storage, deleted);
        string[] ids = [active, changed, inactive, deleted];

        Task Run(string op, SchedulerReplica replica, string id) => op switch
        {
            "upsert" => new ScheduleJobUpsertedConsumer(replica.Registry).Consume(new ScheduleJobUpsertedEvent { ItemId = id, TenantId = world.TenantId }),
            "delete" => new ScheduleJobDeletedConsumer(replica.Registry).Consume(new ScheduleJobDeletedEvent { ItemId = id, TenantId = world.TenantId }),
            _ => replica.Registry.RegisterAllAsync(CancellationToken.None),
        };

        // In order, alternating replicas.
        var turn = 0;
        foreach (var op in new[] { first, second, third })
        {
            foreach (var id in ids)
            {
                await Run(op, turn++ % 2 == 0 ? a : b, id);
                if (op == "reseed") break; // one reseed covers every schedule
            }
        }

        AssertExactlyTheActiveSchedules();

        // All at once, both replicas, in the given order of starting.
        world.SeedJob(a.Storage, deleted);
        world.SeedJob(b.Storage, inactive);
        var all = new List<Task>();
        foreach (var op in new[] { first, second, third })
        {
            foreach (var id in ids)
            {
                all.Add(Task.Run(() => Run(op, a, id)));
                all.Add(Task.Run(() => Run(op, b, id)));
            }
        }

        await Task.WhenAll(all).WaitAsync(TimeSpan.FromSeconds(90));
        AssertExactlyTheActiveSchedules();

        void AssertExactlyTheActiveSchedules()
        {
            var jobs = SchedulerWorld.Jobs(b.Storage);
            jobs.Keys.Should().BeEquivalentTo([world.JobId(active), world.JobId(changed)]);
            jobs[world.JobId(active)].Cron.Should().Be("0 9 * * *");
            jobs[world.JobId(active)].TimeZoneId.Should().Be("Asia/Dhaka");
            jobs[world.JobId(changed)].Cron.Should().Be("15 * * * *");
            jobs[world.JobId(changed)].TimeZoneId.Should().Be("UTC");
        }
    }
}
