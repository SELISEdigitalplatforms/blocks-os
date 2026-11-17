using Blocks.Genesis;
using FluentAssertions;
using Monitor.DomainService.Health;
using Moq;
using StackExchange.Redis;
using Testcontainers.Redis;

namespace Monitor.DomainService.Tests.Health
{
    public class InMemoryHeartbeatStoreTests
    {
        [Fact]
        public async Task UnknownItem_HasNoPing()
        {
            var store = new InMemoryHeartbeatStore();

            (await store.GetLastPingAsync("nobody")).Should().BeNull();
        }

        [Fact]
        public async Task RecordedPing_IsReturned_AndALaterOneReplacesIt()
        {
            var store = new InMemoryHeartbeatStore();
            var first = DateTimeOffset.UtcNow.AddMinutes(-5);
            var second = DateTimeOffset.UtcNow;

            await store.RecordPingAsync("m1", first);
            (await store.GetLastPingAsync("m1")).Should().Be(first);

            await store.RecordPingAsync("m1", second);
            (await store.GetLastPingAsync("m1")).Should().Be(second);
        }
    }

    public sealed class RedisHeartbeatFixture : IAsyncLifetime
    {
        public RedisContainer Container { get; } = new RedisBuilder("redis:7.4-alpine").Build();

        public Task InitializeAsync() => Container.StartAsync();

        public Task DisposeAsync() => Container.DisposeAsync().AsTask();
    }

    public class RedisHeartbeatStoreTests : IClassFixture<RedisHeartbeatFixture>
    {
        private readonly RedisHeartbeatFixture _redis;

        public RedisHeartbeatStoreTests(RedisHeartbeatFixture redis) => _redis = redis;

        private static RedisHeartbeatStore NewStore(ConnectionMultiplexer multiplexer)
        {
            var cache = new Mock<ICacheClient>();
            cache.Setup(c => c.CacheDatabase()).Returns(() => multiplexer.GetDatabase());
            return new RedisHeartbeatStore(cache.Object);
        }

        [Fact]
        public async Task PingRecordedByOneInstance_IsReadByAnotherWithItsOwnMultiplexer()
        {
            var connection = _redis.Container.GetConnectionString();
            await using var a = await ConnectionMultiplexer.ConnectAsync(connection);
            await using var b = await ConnectionMultiplexer.ConnectAsync(connection);
            var at = new DateTimeOffset(2026, 11, 17, 10, 30, 0, TimeSpan.Zero);

            await NewStore(a).RecordPingAsync("item-1", at);

            (await NewStore(b).GetLastPingAsync("item-1")).Should().Be(at);
            (await NewStore(b).GetLastPingAsync("other")).Should().BeNull();
        }

        [Fact]
        public async Task PingIsStoredUnderTheDocumentedKey()
        {
            await using var m = await ConnectionMultiplexer.ConnectAsync(_redis.Container.GetConnectionString());

            await NewStore(m).RecordPingAsync("key-check", DateTimeOffset.UtcNow);

            (await m.GetDatabase().KeyExistsAsync("monitor:heartbeat:key-check")).Should().BeTrue();
        }
    }
}
