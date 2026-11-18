using System.Collections.Concurrent;
using System.Text.Json;
using Blocks.Genesis;
using FluentAssertions;
using Hangfire;
using Hangfire.MemoryStorage;
using Hangfire.Storage;
using Scheduler.DomainService.Models;
using Scheduler.DomainService.Services;
using Scheduler.DomainService.Utils;

namespace Workers.Tests.SchedulerHost;

/// <summary>
/// Hangfire on shared Mongo storage (design §9.2), with real Hangfire servers on EphemeralMongo. Timing: occurrences
/// every 2 s, scheduler polling 1 s. Safety is asserted strictly (an occurrence never fires twice, a missed one never
/// fires late); liveness loosely (some occurrences fire), since CI has 2 vCPUs.
/// </summary>
[Collection(SchedulerCollection.Name)]
public sealed class HangfireScaleOutTests(SchedulerRedisFixture redis)
{
    private static readonly TimeSpan Polling = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task Two_servers_on_one_mongo_fire_each_occurrence_once()
    {
        using var world = new SchedulerWorld();
        await using var a = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString);
        await using var b = await SchedulerReplica.ConnectAsync("b", world, redis.ConnectionString);
        var id = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId(), cron: "*/2 * * * * *")).ItemId;
        await a.Registry.ApplyScheduleAsync(world.TenantId, id, CancellationToken.None);

        var fires = new ConcurrentQueue<Fire>();
        a.StartServer(fires, Polling);
        b.StartServer(fires, Polling);
        await Task.Delay(TimeSpan.FromSeconds(16));
        a.StopServer();
        b.StopServer();

        var all = fires.ToList();
        all.Should().OnlyContain(f => f.RecurringJobId == world.JobId(id));
        all.GroupBy(f => f.Occurrence).Where(g => g.Count() > 1).Should().BeEmpty("one occurrence fires once, on one server");
        world.Sent.Count.Should().Be(all.Count, "every fire sends exactly one message");
        all.Count.Should().BeGreaterThanOrEqualTo(3, "about 8 occurrences were due (liveness, loosely)");
    }

    [Fact]
    public async Task A_fire_sends_PublishScheduleCommand_to_the_workflow_trigger_queue_as_today()
    {
        using var world = new SchedulerWorld();
        await using var replica = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString);
        var schedule = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId(), cron: "*/2 * * * * *"));
        await replica.Registry.ApplyScheduleAsync(world.TenantId, schedule.ItemId, CancellationToken.None);

        var fires = new ConcurrentQueue<Fire>();
        replica.StartServer(fires, Polling);
        (await Poll.UntilAsync(() => !world.Sent.IsEmpty, TimeSpan.FromSeconds(30))).Should().BeTrue();
        replica.StopServer();

        world.Sent.TryPeek(out var sent).Should().BeTrue();
        sent!.ConsumerName.Should().Be("blocks_logic_workflow_scheduler_trigger_listener");
        sent.ConsumerName.Should().Be(SchedulerConstants.WorkflowSchedulerTriggerQueue);
        sent.Payload.Should().BeOfType<PublishScheduleCommand>();
        JsonSerializer.Serialize(sent.Payload).Should().Be(JsonSerializer.Serialize(new PublishScheduleCommand().Build(schedule)));
    }

    [Fact]
    public async Task Jobs_are_registered_with_misfire_handling_Ignorable()
    {
        using var world = new SchedulerWorld();
        await using var replica = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString);
        var id = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;

        await replica.Registry.ApplyScheduleAsync(world.TenantId, id, CancellationToken.None);

        using var connection = replica.Storage.GetConnection();
        var hash = connection.GetAllEntriesFromHash("recurring-job:" + world.JobId(id));
        Enum.Parse<MisfireHandlingMode>(hash["Misfire"]).Should().Be(MisfireHandlingMode.Ignorable);
    }

    /// <summary>
    /// The job (every 10 s) is registered while no server runs, and occurrences pass. The server starts 4 s after an
    /// occurrence: that one is missed by more than Hangfire's precision (twice the 1 s polling) and must not fire late;
    /// the next is due 6 s after the start and fires on time. The control registers the same job the old way
    /// (Relaxed), which fires the missed occurrence at once: the late fire this test catches.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Missed_occurrences_never_fire_late_after_downtime(bool registry)
    {
        using var world = new SchedulerWorld();
        await using var replica = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString);
        var id = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId(), cron: "*/10 * * * * *")).ItemId;
        if (registry)
        {
            await replica.Registry.ApplyScheduleAsync(world.TenantId, id, CancellationToken.None);
        }
        else
        {
            world.SeedJob(replica.Storage, id, cron: "*/10 * * * * *"); // the old options: MisfireHandlingMode.Relaxed
        }

        // "Downtime": at least one occurrence passes with no server; then start 4 s after an occurrence.
        await Task.Delay(TimeSpan.FromSeconds(11));
        while (DateTime.UtcNow.Second % 10 != 4)
        {
            await Task.Delay(50);
        }

        var startedUtc = DateTime.UtcNow;
        var fires = new ConcurrentQueue<Fire>();
        replica.StartServer(fires, Polling);
        await Task.Delay(TimeSpan.FromSeconds(registry ? 12 : 4));
        replica.StopServer();

        if (registry)
        {
            var nextOccurrence = new DateTimeOffset(startedUtc.AddTicks(-(startedUtc.Ticks % TimeSpan.TicksPerSecond))).ToUnixTimeSeconds() + 6;
            fires.Should().OnlyContain(f => f.Occurrence >= nextOccurrence, "a missed occurrence is ignored, never fired late");
            fires.Should().OnlyContain(f => f.PerformedUtc >= startedUtc + TimeSpan.FromSeconds(5));
            fires.Should().NotBeEmpty("the occurrence 6 s after the start fires (liveness, loosely)");
        }
        else
        {
            fires.Should().Contain(f => f.PerformedUtc < startedUtc + TimeSpan.FromSeconds(4), "Relaxed fires the missed occurrence at once");
        }
    }

    /// <summary>
    /// SPEC6 time zones: a schedule in Asia/Dhaka is registered on the shared storage with the same zone and the same
    /// next run as the old in-memory scheduler computed (Hangfire MemoryStorage, the old registration options).
    /// </summary>
    [Fact]
    public async Task Asia_Dhaka_schedule_runs_at_the_same_local_time_as_the_in_memory_scheduler()
    {
        using var world = new SchedulerWorld();
        await using var replica = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString);
        var schedule = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId(), cron: "0 9 * * *", timeZone: "Asia/Dhaka"));

        await replica.Registry.ApplyScheduleAsync(world.TenantId, schedule.ItemId, CancellationToken.None);

        // The old Scheduler.Worker: MemoryStorage, RecurringJobOptions { TimeZone = the resolved zone }.
        var memory = new MemoryStorage();
        var tenantId = world.TenantId;
        new RecurringJobManager(memory).AddOrUpdate<SchedulePublisherService>(
            world.JobId(schedule.ItemId), p => p.Publish(schedule.ItemId, tenantId), schedule.CronExpression,
            new RecurringJobOptions { TimeZone = ScheduleTimeZones.Resolve("Asia/Dhaka") });

        var shared = SchedulerWorld.Jobs(replica.Storage)[world.JobId(schedule.ItemId)];
        var old = SchedulerWorld.Jobs(memory)[world.JobId(schedule.ItemId)];
        shared.TimeZoneId.Should().Be(old.TimeZoneId);
        shared.NextExecution.Should().NotBeNull();
        shared.NextExecution.Should().Be(old.NextExecution);
        shared.NextExecution.Should().Be(ScheduleTimeZones.NextOccurrenceUtc("0 9 * * *", "Asia/Dhaka", DateTime.UtcNow, null, null));

        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(shared.NextExecution!.Value, DateTimeKind.Utc), ScheduleTimeZones.Resolve("Asia/Dhaka"));
        local.TimeOfDay.Should().Be(TimeSpan.FromHours(9));
        shared.NextExecution!.Value.TimeOfDay.Should().Be(TimeSpan.FromHours(3), "Asia/Dhaka is UTC+6");
    }
}
