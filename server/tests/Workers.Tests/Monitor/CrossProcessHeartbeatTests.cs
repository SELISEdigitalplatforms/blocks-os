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
            MonitorConfigurationType = MonitorConfigurationTypes.InboundPing,
        };
        // The Api took the ping 30 s ago; the worker's queue says the check is due now.
        var pingedAt = DateTimeOffset.UtcNow.AddSeconds(-30);
        await apiStore.RecordPingAsync(itemId, pingedAt);

        var queue = new HealthQueueManager();
        queue.Enqueue(new HealthQueueTask(config) { NextExecutionTime = DateTime.UtcNow.AddSeconds(-1) });
        var incidents = new Mock<IDbContextProvider> { DefaultValue = DefaultValue.Mock };
        var secret = Mock.Of<IBlocksSecret>();
        var access = Mock.Of<IMonitorDataAccess>();
        var repo = new HealthConfigurationRepoService(NullLogger<HealthConfigurationRepoService>.Instance, incidents.Object, secret, access);
        var incidentService = new HealthIncidentService(NullLogger<HealthIncidentService>.Instance, incidents.Object, repo, null!, null!, secret, access);
        var checker = new QueueOnlyHealthCheckService(queue, repo, incidentService, workerStore);

        using var cts = new CancellationTokenSource();
        var run = Task.Run(() => checker.StartAsync(cts.Token));
        var moved = await Poll.UntilAsync(() => queue.Peek() is { } t && t.NextExecutionTime > DateTime.UtcNow, TimeSpan.FromSeconds(10));
        await cts.CancelAsync();
        await Task.WhenAny(run, Task.Delay(5000));

        moved.Should().BeTrue();
        var next = queue.GetAll().Single(t => t.Config.ItemId == itemId).NextExecutionTime;
        // The ping's deadline (pinged + 70 s, about 40 s from now), not "No ping" + one deadline (70 s from now).
        next.Should().BeCloseTo(pingedAt.UtcDateTime.AddSeconds(70), TimeSpan.FromSeconds(2));
    }

    /// <summary>The real worker loop; the database reload is a no-op (the queue is filled by the test).</summary>
    private sealed class QueueOnlyHealthCheckService(
        HealthQueueManager queue, HealthConfigurationRepoService repo, HealthIncidentService incidents, IHeartbeatStore store)
        : HealthCheckService(queue, NullLogger<HealthCheckService>.Instance, repo, incidents, store, workerCount: 1)
    {
        public override Task LoadMonitorsFromDatabaseAsync() => Task.CompletedTask;
    }

    private static ICacheClient Cache(ConnectionMultiplexer connection)
    {
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.CacheDatabase()).Returns(() => connection.GetDatabase());
        return cache.Object;
    }
}
