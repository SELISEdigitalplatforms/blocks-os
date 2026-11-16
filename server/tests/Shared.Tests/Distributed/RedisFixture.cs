using System.Net;
using System.Net.Sockets;
using Blocks.Distributed;
using Blocks.Genesis;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StackExchange.Redis;
using Testcontainers.Redis;

namespace Shared.Tests.Distributed;

/// <summary>One Redis container shared by the Distributed tests (they run one at a time: timing matters).</summary>
public sealed class RedisFixture : IAsyncLifetime
{
    public const string Image = "redis:7.4-alpine";

    public RedisContainer Container { get; } = new RedisBuilder(Image).Build();

    public string ConnectionString => Container.GetConnectionString();

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();
}

[CollectionDefinition(Name)]
public sealed class RedisCollection : ICollectionFixture<RedisFixture>
{
    public const string Name = "Distributed redis";
}

/// <summary>
/// One "replica": its own <see cref="ConnectionMultiplexer"/> (configured like Genesis <c>RedisClient</c>) behind an
/// <see cref="ICacheClient"/>, with the four services built on it.
/// </summary>
internal sealed class RedisNode : IAsyncDisposable
{
    private RedisNode(ConnectionMultiplexer multiplexer, DistributedOptions options)
    {
        Multiplexer = multiplexer;
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.CacheDatabase()).Returns(() => multiplexer.GetDatabase());
        Cache = cache.Object;
        var opts = Options.Create(options);
        Lock = new RedisDistributedLock(Cache, opts, NullLogger<RedisDistributedLock>.Instance);
        Lease = new RedisLeaderLease(Lock, opts, NullLogger<RedisLeaderLease>.Instance);
        Semaphore = new RedisDistributedSemaphore(Cache, opts, NullLogger<RedisDistributedSemaphore>.Instance);
        Signal = new RedisClusterSignal(Cache, opts, NullLogger<RedisClusterSignal>.Instance);
    }

    public ConnectionMultiplexer Multiplexer { get; }
    public ICacheClient Cache { get; }
    public RedisDistributedLock Lock { get; }
    public RedisLeaderLease Lease { get; }
    public RedisDistributedSemaphore Semaphore { get; }
    public RedisClusterSignal Signal { get; }

    public static async Task<RedisNode> ConnectAsync(string connectionString, DistributedOptions? options = null)
    {
        // Same settings as Genesis RedisClient.
        var config = ConfigurationOptions.Parse(connectionString, true);
        config.AbortOnConnectFail = false;
        config.ConnectRetry = 3;
        var multiplexer = await ConnectionMultiplexer.ConnectAsync(config);
        return new RedisNode(multiplexer, options ?? new DistributedOptions());
    }

    /// <summary>A node pointed at a local port nothing listens on.</summary>
    public static Task<RedisNode> ConnectToClosedPortAsync(DistributedOptions? options = null)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return ConnectAsync($"127.0.0.1:{port},connectTimeout=1000", options);
    }

    public ValueTask DisposeAsync() => Multiplexer.DisposeAsync();
}

internal static class Wait
{
    /// <summary>Polls <paramref name="condition"/> until true or <paramref name="timeout"/>; returns the result.</summary>
    public static async Task<bool> UntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(20);
        }

        return condition();
    }

    public static string Key() => "test-" + Guid.NewGuid().ToString("N");
}
