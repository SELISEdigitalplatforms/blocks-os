using FluentAssertions;
using Hangfire;
using Hangfire.Common;
using Scheduler.DomainService.Services;

namespace Workers.Tests.SchedulerHost;

/// <summary>
/// The lock is checked again after the write: a write that took longer than the lock ttl may have landed after
/// another replica's apply, so the apply runs again and the jobs end as stored. And a stored schedule whose cron is
/// invalid is removed (and its owner told) instead of failing every apply and reseed. Real Redis and Mongo.
/// </summary>
[Collection(SchedulerCollection.Name)]
public sealed class ScheduleWriteFenceTests(SchedulerRedisFixture redis)
{
    [Fact]
    public async Task A_write_that_outlived_its_lock_is_applied_again()
    {
        using var world = new SchedulerWorld();
        var gate = new GatedJobManager();
        var setup = new ReplicaSetup { WrapJobs = jobs => gate.Wrap(jobs) };
        await using var slow = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString, setup: setup);
        await using var fast = await SchedulerReplica.ConnectAsync("b", world, redis.ConnectionString);
        var id = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;

        // a read "active" and is inside AddOrUpdate when its 3 s lock runs out; the schedule is deleted and b applies.
        gate.Arm();
        var stale = slow.Registry.ApplyScheduleAsync(world.TenantId, id, CancellationToken.None);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        world.Delete(id);
        await Task.Delay(SchedulerReplica.FastOptions().LockTtl + TimeSpan.FromSeconds(1));
        await fast.Registry.ApplyScheduleAsync(world.TenantId, id, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        gate.Release(); // a's stale add lands now, after b's apply
        await stale.WaitAsync(TimeSpan.FromSeconds(30));

        SchedulerWorld.Jobs(fast.Storage).Should().BeEmpty("a saw its lock was lost after the write and applied again");
    }

    [Fact]
    public async Task An_invalid_stored_cron_is_removed_and_does_not_fail_the_reseed()
    {
        using var world = new SchedulerWorld();
        await using var replica = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString);
        var valid = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;
        var invalid = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId(), cron: "every day at nine")).ItemId;
        world.SeedJob(replica.Storage, invalid);

        await replica.Registry.Invoking(r => r.ApplyScheduleAsync(world.TenantId, invalid, CancellationToken.None)).Should().NotThrowAsync();
        await replica.Registry.Invoking(r => r.RegisterAllAsync(CancellationToken.None)).Should().NotThrowAsync();

        SchedulerWorld.Jobs(replica.Storage).Keys.Should().Equal(world.JobId(valid));
    }

    /// <summary>Wraps the replica's job manager; while armed, the next AddOrUpdate waits inside the write.</summary>
    internal sealed class GatedJobManager
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Arm() => Volatile.Write(ref _armed, 1);

        public void Release() => _release.TrySetResult();

        public IRecurringJobManager Wrap(IRecurringJobManager inner) => new Manager(inner, this);

        private sealed class Manager(IRecurringJobManager inner, GatedJobManager gate) : IRecurringJobManager
        {
            public void AddOrUpdate(string recurringJobId, Job job, string cronExpression, RecurringJobOptions options)
            {
                if (Interlocked.Exchange(ref gate._armed, 0) == 1)
                {
                    gate.Entered.TrySetResult();
                    gate._release.Task.Wait();
                }

                inner.AddOrUpdate(recurringJobId, job, cronExpression, options);
            }

            public void Trigger(string recurringJobId) => inner.Trigger(recurringJobId);

            public void RemoveIfExists(string recurringJobId) => inner.RemoveIfExists(recurringJobId);
        }
    }
}
