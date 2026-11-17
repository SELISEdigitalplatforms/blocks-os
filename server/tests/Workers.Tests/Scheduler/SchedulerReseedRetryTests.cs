using Blocks.TestSupport;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Scheduler.DomainService.Services;
using Testcontainers.Redis;

namespace Workers.Tests.SchedulerHost;

/// <summary>A Redis container of its own, so pausing it does not disturb the other scheduler tests.</summary>
public sealed class PausableRedisFixture : IAsyncLifetime
{
    public RedisContainer Container { get; } = new RedisBuilder("redis:7.4-alpine").Build();

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();
}

/// <summary>
/// Design §9.2: a reseed failure retries instead of stopping the host. With Redis paused no schedule is applied (never
/// unlocked) and the reseed keeps retrying; once Redis answers, the next attempt registers the schedules.
/// </summary>
[Collection(SchedulerCollection.Name)]
public sealed class SchedulerReseedRetryTests(PausableRedisFixture redis) : IClassFixture<PausableRedisFixture>
{
    [Fact]
    public async Task Reseed_retries_while_redis_is_down_and_registers_once_it_is_back()
    {
        using var world = new SchedulerWorld();
        var options = new ScheduleApplyOptions { LockTtl = TimeSpan.FromSeconds(3), LockWait = TimeSpan.FromSeconds(3) };
        await using var replica = await SchedulerReplica.ConnectAsync("a", world, redis.Container.GetConnectionString(), options);
        var id = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;
        var logger = new RecordingLogger<SchedulerReseedHostedService>();
        var exitCode = Environment.ExitCode;
        var service = new SchedulerReseedHostedService(replica.Registry, new ShortDelays(), logger);

        await redis.Container.PauseAsync();
        try
        {
            await service.StartAsync(CancellationToken.None);
            (await Poll.UntilAsync(() => Failures(logger) >= 2, TimeSpan.FromSeconds(60))).Should().BeTrue("the reseed keeps retrying");
            SchedulerWorld.Jobs(replica.Storage).Should().BeEmpty("nothing is applied without the lock");
            service.ExecuteTask!.IsCompleted.Should().BeFalse("a failed reseed never ends the service or the host");
        }
        finally
        {
            await redis.Container.UnpauseAsync();
        }

        await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(60));
        SchedulerWorld.Jobs(replica.Storage).Keys.Should().Equal(world.JobId(id));
        Environment.ExitCode.Should().Be(exitCode);
        await service.StopAsync(CancellationToken.None);
        service.Dispose();
    }

    private static int Failures(RecordingLogger<SchedulerReseedHostedService> logger)
    {
        lock (logger.Entries)
        {
            return logger.Entries.Count(e => e.Level == LogLevel.Warning);
        }
    }

    /// <summary>Every wait between attempts is 200 ms, so the test sees several attempts quickly.</summary>
    private sealed class ShortDelays : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(callback, state, dueTime == Timeout.InfiniteTimeSpan ? dueTime : TimeSpan.FromMilliseconds(200), period);
    }
}
