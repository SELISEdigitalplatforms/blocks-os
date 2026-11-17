using System.Diagnostics;
using Blocks.Distributed;
using FluentAssertions;
using Testcontainers.Redis;

namespace Shared.Tests.Distributed;

/// <summary>A Redis container of its own, so pausing it does not disturb the other tests.</summary>
public sealed class OutageRedisFixture : IAsyncLifetime
{
    public RedisContainer Container { get; } = new RedisBuilder(RedisFixture.Image).Build();

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();
}

/// <summary>
/// Review rule: when Redis is unavailable while taking a lock or lease, the work is skipped and retried later;
/// it never runs unlocked.
/// </summary>
[Collection(RedisCollection.Name)]
public sealed class RedisOutageTests(OutageRedisFixture redis) : IClassFixture<OutageRedisFixture>
{
    private static readonly TimeSpan Ttl = LeaderLeaseTests.Ttl;

    /// <summary>Ttl for the plain lock tests: their bound is "gives up within the ttl", not a renewal.</summary>
    private static readonly TimeSpan LockTtl = TimeSpan.FromSeconds(2);

    [Fact]
    public async Task TryAcquire_returns_null_without_throwing_when_nothing_listens()
    {
        await using var node = await RedisNode.ConnectToClosedPortAsync();
        var clock = Stopwatch.StartNew();

        var handle = await node.Lock.TryAcquireAsync(Wait.Key(), TimeSpan.FromSeconds(2), default);

        handle.Should().BeNull();
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task TryEnter_returns_null_without_throwing_when_nothing_listens()
    {
        await using var node = await RedisNode.ConnectToClosedPortAsync();

        var permit = await node.Semaphore.TryEnterAsync(Wait.Key(), 8, TimeSpan.FromSeconds(1), default);

        permit.Should().BeNull();
    }

    [Fact]
    public async Task Leader_work_never_starts_when_nothing_listens()
    {
        await using var node = await RedisNode.ConnectToClosedPortAsync(LeaderLeaseTests.Options());
        var work = new LeaderWork();
        using var cts = new CancellationTokenSource(Ttl); // three attempts

        await node.Lease.RunWhileLeaderAsync(Wait.Key(), work.RunAsync, cts.Token).WaitAsync(Ttl * 3);

        work.Starts.Should().Be(0);
    }

    [Fact]
    public async Task TryAcquire_returns_null_within_ttl_when_redis_is_paused()
    {
        await using var node = await RedisNode.ConnectAsync(redis.Container.GetConnectionString());
        (await node.Lock.TryAcquireAsync(Wait.Key(), LockTtl, default)).Should().NotBeNull("Redis is up");

        await redis.Container.PauseAsync();
        try
        {
            var clock = Stopwatch.StartNew();
            var handle = await node.Lock.TryAcquireAsync(Wait.Key(), LockTtl, default);

            handle.Should().BeNull();
            clock.Elapsed.Should().BeLessThan(LockTtl + TimeSpan.FromSeconds(1));
        }
        finally
        {
            await redis.Container.UnpauseAsync();
        }
    }

    [Fact]
    public async Task Extend_returns_false_and_the_handle_is_lost_when_redis_is_paused()
    {
        await using var node = await RedisNode.ConnectAsync(redis.Container.GetConnectionString());
        var handle = await node.Lock.TryAcquireAsync(Wait.Key(), LockTtl, default);
        handle.Should().NotBeNull();

        await redis.Container.PauseAsync();
        try
        {
            var clock = Stopwatch.StartNew();

            (await handle!.ExtendAsync(LockTtl)).Should().BeFalse();
            clock.Elapsed.Should().BeLessThan(LockTtl + TimeSpan.FromSeconds(1));
            handle.IsHeld.Should().BeFalse();
        }
        finally
        {
            await redis.Container.UnpauseAsync();
        }
    }

    [Fact]
    public async Task Leader_work_is_cancelled_within_ttl_when_redis_is_paused_and_resumes_after()
    {
        await using var node = await RedisNode.ConnectAsync(redis.Container.GetConnectionString(), LeaderLeaseTests.Options());
        var work = new LeaderWork();
        using var cts = new CancellationTokenSource();
        var run = node.Lease.RunWhileLeaderAsync(Wait.Key(), work.RunAsync, cts.Token);
        await work.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        work.Reset();

        Stopwatch clock;
        await redis.Container.PauseAsync();
        try
        {
            clock = Stopwatch.StartNew();
            await work.Cancelled.Task.WaitAsync(Ttl * 2);
            clock.Elapsed.Should().BeLessThan(Ttl);

            // While Redis is down the work is skipped, never run unlocked (three retries).
            await Task.Delay(Ttl);
            work.Started.Task.IsCompleted.Should().BeFalse();
            run.IsCompleted.Should().BeFalse();
        }
        finally
        {
            await redis.Container.UnpauseAsync();
        }

        // Retried later: leadership comes back once Redis does.
        await work.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await cts.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Leader_work_is_cancelled_within_ttl_when_redis_is_stopped()
    {
        await using var own = new RedisBuilder(RedisFixture.Image).Build();
        await own.StartAsync();
        await using var node = await RedisNode.ConnectAsync(own.GetConnectionString(), LeaderLeaseTests.Options());
        var work = new LeaderWork();
        using var cts = new CancellationTokenSource();
        var run = node.Lease.RunWhileLeaderAsync(Wait.Key(), work.RunAsync, cts.Token);
        await work.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        work.Reset();

        var clock = Stopwatch.StartNew();
        await own.StopAsync();
        await work.Cancelled.Task.WaitAsync(Ttl * 2);

        clock.Elapsed.Should().BeLessThan(Ttl);
        await Task.Delay(Ttl);
        work.Started.Task.IsCompleted.Should().BeFalse();
        await cts.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task TryEnter_returns_null_when_redis_is_paused()
    {
        await using var node = await RedisNode.ConnectAsync(redis.Container.GetConnectionString());

        await redis.Container.PauseAsync();
        try
        {
            var clock = Stopwatch.StartNew();
            var permit = await node.Semaphore.TryEnterAsync(Wait.Key(), 8, TimeSpan.FromSeconds(1), default);

            permit.Should().BeNull();
            clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3));
        }
        finally
        {
            await redis.Container.UnpauseAsync();
        }
    }
}
