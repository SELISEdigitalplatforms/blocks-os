using System.Collections.Concurrent;
using FluentAssertions;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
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

        SchedulerHangfireStorage.ConfigureServer(options);

        options.WorkerCount.Should().Be(5);
        options.ShutdownTimeout.Should().BeGreaterThan(SchedulePublisherService.WebhookTimeout);
        options.SchedulePollingInterval.Should().Be(TimeSpan.FromSeconds(15));
        SchedulerHangfireStorage.MaxStartDelay.Should().BeGreaterThanOrEqualTo(options.SchedulePollingInterval * 2,
            "a run inside Hangfire's misfire precision is never skipped");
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
