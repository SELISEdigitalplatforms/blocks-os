using System.Collections.Concurrent;
using FluentAssertions;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Scheduler.DomainService.Services;
using Scheduler.DomainService.Utils;

namespace Workers.Tests.SchedulerHost;

/// <summary>
/// A fired job can run twice: Hangfire requeues it after the invisibility timeout or an aborted deploy, and
/// <c>PublishScheduleCommand</c> carries no occurrence id. Each run first claims its occurrence (recurring job id plus
/// the scheduled <c>Time</c>) in <c>blocks_logic_scheduler.scheduler.occurrences</c>; a claimed occurrence, or a run
/// that starts long after its occurrence, is skipped. Real Hangfire servers on real Mongo.
/// </summary>
[Collection(SchedulerCollection.Name)]
public sealed class HangfireOccurrenceTests(SchedulerRedisFixture redis)
{
    [Fact]
    public async Task The_same_occurrence_executed_twice_sends_once()
    {
        using var world = new SchedulerWorld();
        await using var a = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString);
        await using var b = await SchedulerReplica.ConnectAsync("b", world, redis.ConnectionString);
        var id = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;
        var occurrence = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var fires = new ConcurrentQueue<Fire>();
        a.StartServer(fires, TimeSpan.FromSeconds(1));
        b.StartServer(fires, TimeSpan.FromSeconds(1));

        var first = EnqueueOccurrence(a, world, id, occurrence);
        (await Poll.UntilAsync(() => world.Sent.Count == 1, TimeSpan.FromSeconds(30))).Should().BeTrue();

        // The same job run again (as after an invisibility timeout), and a second job for the same occurrence.
        new BackgroundJobClient(a.Storage).Requeue(first);
        var second = EnqueueOccurrence(b, world, id, occurrence);
        (await Poll.UntilAsync(() => StateOf(a, second) == DeletedState.StateName && StateOf(a, first) == DeletedState.StateName,
            TimeSpan.FromSeconds(30))).Should().BeTrue("both later runs are skipped (Deleted by the guard)");

        world.Sent.Should().ContainSingle("one occurrence is sent once");
    }

    [Fact]
    public async Task A_run_that_starts_long_after_its_occurrence_is_skipped()
    {
        using var world = new SchedulerWorld();
        await using var a = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString);
        var id = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;
        a.StartServer(new ConcurrentQueue<Fire>(), TimeSpan.FromSeconds(1));

        var late = EnqueueOccurrence(a, world, id, DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds());

        (await Poll.UntilAsync(() => StateOf(a, late) == DeletedState.StateName, TimeSpan.FromSeconds(30))).Should().BeTrue();
        world.Sent.Should().BeEmpty("a run ten minutes after its occurrence is beyond the misfire window");
    }

    [Fact]
    public void A_claim_is_taken_once_and_only_its_owner_releases_it()
    {
        using var world = new SchedulerWorld();
        var claims = new OccurrenceClaims(world.Mongo.Client.GetDatabase(world.HangfireDatabase));
        var now = DateTime.UtcNow;

        claims.TryClaim("s-1-t-1|100", "run-1", now).Should().BeTrue();
        claims.TryClaim("s-1-t-1|100", "run-2", now).Should().BeFalse("the occurrence is claimed");
        claims.TryClaim("s-1-t-1|103", "run-2", now).Should().BeTrue("another occurrence");

        claims.Release("s-1-t-1|100", "run-2");
        claims.TryClaim("s-1-t-1|100", "run-3", now).Should().BeFalse("only the owner releases (a failed run, so its retry can send)");
        claims.Release("s-1-t-1|100", "run-1");
        claims.TryClaim("s-1-t-1|100", "run-3", now).Should().BeTrue();

        var ttl = world.Mongo.Client.GetDatabase(world.HangfireDatabase).GetCollection<BsonDocument>(OccurrenceClaims.CollectionName)
            .Indexes.List().ToList().Single(i => i.Contains("expireAfterSeconds"));
        ttl["expireAfterSeconds"].ToDouble().Should().Be(OccurrenceClaims.Retention.TotalSeconds);
        OccurrenceClaims.Retention.Should().BeGreaterThanOrEqualTo(TimeSpan.FromHours(2));
    }

    [Fact]
    public void Server_options_keep_a_webhook_call_alive_through_shutdown()
    {
        var options = new BackgroundJobServerOptions();

        SchedulerHangfireStorage.ConfigureServer(options, new SchedulerOptions().WorkerCount);

        options.WorkerCount.Should().Be(10);
        options.ShutdownTimeout.Should().BeGreaterThan(SchedulePublisherService.WebhookTimeout);
        options.SchedulePollingInterval.Should().Be(TimeSpan.FromSeconds(15));
        new SchedulerOptions().MaxStartDelay.Should().BeGreaterThanOrEqualTo(options.SchedulePollingInterval * 2,
            "a run inside Hangfire's misfire precision is never skipped");
    }

    [Fact]
    public void Worker_count_and_max_start_delay_default_to_10_and_5_minutes_and_come_from_configuration()
    {
        var defaults = new SchedulerOptions();
        defaults.WorkerCount.Should().Be(10);
        defaults.MaxStartDelay.Should().Be(TimeSpan.FromMinutes(5));

        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Scheduler:MaxStartDelay"] = "00:02:00", ["Scheduler:WorkerCount"] = "3" })
            .Build();
        var configured = new SchedulerOptions();
        configuration.GetSection(SchedulerOptions.SectionName).Bind(configured);

        configured.MaxStartDelay.Should().Be(TimeSpan.FromMinutes(2));
        configured.WorkerCount.Should().Be(3);
        var options = new BackgroundJobServerOptions();
        SchedulerHangfireStorage.ConfigureServer(options, configured.WorkerCount);
        options.WorkerCount.Should().Be(3);
    }

    /// <summary>Alert hook (docs/devops-handoff.md): a Warning with this stable message, one per skipped occurrence.</summary>
    [Fact]
    public async Task A_late_skip_logs_a_stable_warning()
    {
        using var world = new SchedulerWorld();
        await using var a = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString);
        var id = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;
        var log = new Blocks.TestSupport.RecordingLogger<OccurrenceGuardFilter>();
        a.StartServer(new ConcurrentQueue<Fire>(), TimeSpan.FromSeconds(1), log);

        var late = EnqueueOccurrence(a, world, id, DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds());

        (await Poll.UntilAsync(() => StateOf(a, late) == DeletedState.StateName, TimeSpan.FromSeconds(30))).Should().BeTrue();
        log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning
            && e.Message.StartsWith("Scheduler occurrence skipped, started late:", StringComparison.Ordinal)
            && e.Message.Contains(world.JobId(id), StringComparison.Ordinal));
    }

    /// <summary>
    /// A real recurring job (cron every minute) on Mongo storage, fired by Hangfire's own scheduler: the <c>Time</c> the
    /// guard reads is the scheduled occurrence (a minute boundary), not the moment the run happened to start.
    /// </summary>
    [Fact]
    public async Task A_real_recurring_fire_carries_the_scheduled_occurrence_time()
    {
        using var world = new SchedulerWorld();
        await using var a = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString);
        var id = world.Save(SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId())).ItemId;
        var tenantId = world.TenantId;
        var fires = new ConcurrentQueue<Fire>();
        a.StartServer(fires, TimeSpan.FromSeconds(1));
        var before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        new RecurringJobManager(a.Storage).AddOrUpdate<SchedulePublisherService>(
            world.JobId(id), p => p.Publish(id, tenantId), Cron.Minutely(), new RecurringJobOptions());
        var after = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        (await Poll.UntilAsync(() => world.Sent.Count == 1, TimeSpan.FromSeconds(100))).Should().BeTrue("the next minute boundary fires");

        var fire = fires.Should().ContainSingle().Subject;
        fire.RecurringJobId.Should().Be(world.JobId(id));
        (fire.Occurrence % 60).Should().Be(0, "a minute boundary");
        fire.Occurrence.Should().BeInRange(before, after + 60, "the first boundary after registration");
        fire.PerformedUtc.Should().BeOnOrAfter(DateTimeOffset.FromUnixTimeSeconds(fire.Occurrence).UtcDateTime);
        var claim = world.Mongo.Client.GetDatabase(world.HangfireDatabase).GetCollection<BsonDocument>(OccurrenceClaims.CollectionName)
            .Find(new BsonDocument("_id", world.JobId(id) + "|" + fire.Occurrence)).ToList();
        claim.Should().ContainSingle("the guard claimed exactly the scheduled occurrence");
    }

    /// <summary>A throw after the message left must not release the claim: Hangfire's retry would send it again.</summary>
    [Fact]
    public async Task A_throw_after_the_send_keeps_the_claim_so_the_retry_does_not_send_again()
    {
        using var world = new SchedulerWorld();
        var setup = new ReplicaSetup { Recorder = new ThrowingRecorder() };
        await using var a = await SchedulerReplica.ConnectAsync("a", world, redis.ConnectionString, setup: setup);
        var schedule = SchedulerWorld.Workflow(SchedulerWorld.NewScheduleId());
        schedule.Kind = Blocks.Genesis.Entities.Logic.ScheduleKind.Application; // only these are recorded, and the recorder throws
        var id = world.Save(schedule).ItemId;
        a.StartServer(new ConcurrentQueue<Fire>(), TimeSpan.FromSeconds(1));

        var job = EnqueueOccurrence(a, world, id, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        (await Poll.UntilAsync(() => world.Sent.Count == 1 && StateOf(a, job) is "Scheduled" or "Failed", TimeSpan.FromSeconds(30)))
            .Should().BeTrue("the run sent, then threw, and Hangfire scheduled its retry");

        new BackgroundJobClient(a.Storage).Requeue(job); // the retry, without waiting out its delay
        (await Poll.UntilAsync(() => StateOf(a, job) == DeletedState.StateName, TimeSpan.FromSeconds(30)))
            .Should().BeTrue("the claim is still held, so the retry is skipped");
        world.Sent.Should().ContainSingle("the message went out once");
    }

    private sealed class ThrowingRecorder : IScheduleExecutionRecorder
    {
        public Task RecordAsync(Blocks.Genesis.Entities.Logic.ScheduleExecution execution) =>
            throw new InvalidOperationException("history store down");
    }

    /// <summary>A background job for one occurrence of the schedule's recurring job, as the recurring scheduler makes it.</summary>
    private static string EnqueueOccurrence(SchedulerReplica replica, SchedulerWorld world, string scheduleId, long occurrence)
    {
        var tenantId = world.TenantId;
        var client = new BackgroundJobClient(replica.Storage);
        var jobId = client.Create(Job.FromExpression<SchedulePublisherService>(p => p.Publish(scheduleId, tenantId)), new ScheduledState(TimeSpan.FromHours(1)));
        using (var connection = replica.Storage.GetConnection())
        {
            connection.SetJobParameter(jobId, "RecurringJobId", SerializationHelper.Serialize(world.JobId(scheduleId), SerializationOption.User));
            connection.SetJobParameter(jobId, "Time", SerializationHelper.Serialize(occurrence, SerializationOption.User));
        }

        client.Requeue(jobId);
        return jobId;
    }

    private static string? StateOf(SchedulerReplica replica, string jobId)
    {
        using var connection = replica.Storage.GetConnection();
        return connection.GetStateData(jobId)?.Name;
    }
}
