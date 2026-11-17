using Blocks.Genesis;
using FluentAssertions;
using Lmt.ManagedService.Worker;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RabbitMQ.Client;
using StackExchange.Redis;
using Testcontainers.RabbitMq;

namespace Workers.Tests.LmtHost;

/// <summary>
/// Design §9.2: <c>lmt-{id}-logs|traces-worker</c> queues are named per service, not per replica, so replicas of
/// Lmt.ManagedService.Worker are competing consumers of one queue. Checked on a real RabbitMQ.
/// </summary>
public sealed class LmtRabbitMqQueueTests : IAsyncLifetime
{
    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder("rabbitmq:3.13-alpine").Build();

    public Task InitializeAsync() => _rabbit.StartAsync();

    public Task DisposeAsync() => _rabbit.DisposeAsync().AsTask();

    private (LmtWorker Worker, Func<Action<RedisChannel, RedisValue>> Handler) NewReplica()
    {
        var mongo = MongoIntegrationFixture.ConnectionString;
        var secret = new BlocksSecret
        {
            DatabaseConnectionString = mongo,
            RootDatabaseName = "db_" + Guid.NewGuid().ToString("N"),
            LogConnectionString = mongo,
            LogDatabaseName = "logs_" + Guid.NewGuid().ToString("N"),
            TraceConnectionString = mongo,
            TraceDatabaseName = "traces_" + Guid.NewGuid().ToString("N"),
            LmtMessageConnectionString = _rabbit.GetConnectionString(),
        };

        Action<RedisChannel, RedisValue>? handler = null;
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.SubscribeAsync(It.IsAny<string>(), It.IsAny<Action<RedisChannel, RedisValue>>()))
            .Callback<string, Action<RedisChannel, RedisValue>>((_, h) => handler = h)
            .Returns(Task.CompletedTask);

        var worker = new LmtWorker(NullLogger<LmtWorker>.Instance, cache.Object, secret);
        return (worker, () => handler!);
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task Replicas_share_one_queue_per_service_and_kind()
    {
        const string serviceId = "svc-queue-test";
        var first = NewReplica();
        var second = NewReplica();
        await first.Worker.StartAsync(CancellationToken.None);
        await second.Worker.StartAsync(CancellationToken.None);
        try
        {
            var add = "{\"Action\":\"add\",\"ServiceId\":\"" + serviceId + "\"}";
            // ExecuteAsync subscribes to the activity channel after it connected; wait for it.
            await WaitAsync(() => first.Handler() is not null && second.Handler() is not null);
            first.Handler()(default, add);
            second.Handler()(default, add);

            var factory = new ConnectionFactory { Uri = new Uri(_rabbit.GetConnectionString()) };
            await using var connection = await factory.CreateConnectionAsync();
            await using var channel = await connection.CreateChannelAsync();

            foreach (var kind in new[] { "logs", "traces" })
            {
                // Passive declare: the exact per-service name exists and both replicas consume it.
                var queue = await channel.QueueDeclarePassiveAsync($"lmt-{serviceId}-{kind}-worker");
                queue.ConsumerCount.Should().Be(2u, $"{kind}: two replicas, one shared queue");
            }
        }
        finally
        {
            await first.Worker.StopAsync(CancellationToken.None);
            await second.Worker.StopAsync(CancellationToken.None);
        }
    }
}
