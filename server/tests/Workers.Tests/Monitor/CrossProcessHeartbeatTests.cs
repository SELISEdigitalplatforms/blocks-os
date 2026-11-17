using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Monitor.DomainService.Health;
using Monitor.DomainService.Health.HealthWorkerService;
using Monitor.DomainService.Health.Models;
using Monitor.DomainService.Health.Services;
using Monitor.DomainService.Shared.DataAccess;
using Blocks.Genesis.Entities.Monitor;
using Moq;
using Monitor.DomainService.Tests.Utilities;
using StackExchange.Redis;

namespace Workers.Tests.MonitorHost;

/// <summary>
/// The deadline check in <c>HealthCheckService.WorkerLoopAsync</c> reads the shared store: a ping the Api took (another
/// process, its own Redis connection) moves the worker's deadline, so no false "No ping received" is raised.
/// </summary>
[Collection(MonitorRedisCollection.Name)]
public sealed class CrossProcessHeartbeatTests(MonitorRedisFixture redis)
{
    [Fact]
    public async Task A_ping_taken_by_the_Api_moves_the_workers_deadline_instead_of_raising_No_ping()
    {
        await using var apiConnection = await ConnectionMultiplexer.ConnectAsync(redis.ConnectionString);
        await using var workerConnection = await ConnectionMultiplexer.ConnectAsync(redis.ConnectionString);
        var apiStore = new RedisHeartbeatStore(Cache(apiConnection));
        var workerStore = new RedisHeartbeatStore(Cache(workerConnection));

        var itemId = "xp-" + Guid.NewGuid().ToString("N");
        var config = new MonitorConfiguration
        {
            ItemId = itemId, Url = "http://" + itemId, Name = itemId, IntervalInSeconds = 60, GracePeriodInSeconds = 10,
            IsActive = true, MonitorConfigurationType = MonitorConfigurationTypes.InboundPing,
        };
        // The Api took the ping 30 s ago.
        var pingedAt = DateTimeOffset.UtcNow.AddSeconds(-30);
        await apiStore.RecordPingAsync(itemId, pingedAt);

        var queue = new HealthQueueManager();
        var db = new MongoMocks.DbBuilder()
            .With(MongoMocks.Collection(new List<MonitorConfiguration> { config }))
            .With(new List<MonitorIncident>());
        var secret = MongoMocks.BlocksSecret().Object;
        var access = PassThroughMonitorDataAccess.Instance;
        var repo = new HealthConfigurationRepoService(NullLogger<HealthConfigurationRepoService>.Instance, db.Provider, secret, access);
        var incidentService = new HealthIncidentService(NullLogger<HealthIncidentService>.Instance, db.Provider, repo, null!, null!, secret, access);
        var checker = new HealthCheckService(queue, NullLogger<HealthCheckService>.Instance, repo, incidentService, workerStore, workerCount: 1);

        using var cts = new CancellationTokenSource();
        var run = Task.Run(() => checker.StartAsync(cts.Token));
        (await Poll.UntilAsync(() => queue.Contains(itemId), TimeSpan.FromSeconds(5))).Should().BeTrue("the monitor is loaded");
        lock (queue)
        {
            // The worker's queue says the check is due now.
            queue.RemoveByItemId(itemId);
            queue.Enqueue(new HealthQueueTask(config) { NextExecutionTime = DateTime.UtcNow.AddSeconds(-1) });
        }

        var moved = await Poll.UntilAsync(() => queue.Peek() is { } t && t.NextExecutionTime > DateTime.UtcNow, TimeSpan.FromSeconds(10));
        await cts.CancelAsync();
        await Task.WhenAny(run, Task.Delay(5000));

        moved.Should().BeTrue();
        var next = queue.GetAll().Single(t => t.Config.ItemId == itemId).NextExecutionTime;
        // The ping's deadline (pinged + 70 s, about 40 s from now), not "No ping" + one deadline (70 s from now).
        next.Should().BeCloseTo(pingedAt.UtcDateTime.AddSeconds(70), TimeSpan.FromSeconds(2));
    }

    private static ICacheClient Cache(ConnectionMultiplexer connection)
    {
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.CacheDatabase()).Returns(() => connection.GetDatabase());
        return cache.Object;
    }
}
