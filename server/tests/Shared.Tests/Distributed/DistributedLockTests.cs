using System.Diagnostics;
using Blocks.Distributed;
using Microsoft.Extensions.Logging.Abstractions;
using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Shared.Tests.Distributed;

[Collection(RedisCollection.Name)]
public sealed class DistributedLockTests(RedisFixture redis)
{
    [Fact]
    public async Task Only_one_of_two_clients_gets_the_lock()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString);
        var key = Wait.Key();

        await using var first = await a.Lock.TryAcquireAsync(key, TimeSpan.FromSeconds(10), default);
        var second = await b.Lock.TryAcquireAsync(key, TimeSpan.FromSeconds(10), default);

        first.Should().NotBeNull();
        first!.IsHeld.Should().BeTrue();
        second.Should().BeNull();
    }

    [Fact]
    public async Task Handle_extended_past_the_original_ttl_stays_held()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString);
        var key = Wait.Key();

        // 2 s leaves the extend 1.5 s of validity to answer in, even on a busy runner.
        await using var handle = await a.Lock.TryAcquireAsync(key, TimeSpan.FromSeconds(2), default);
        handle.Should().NotBeNull();
        await Task.Delay(500);
        (await handle!.ExtendAsync(TimeSpan.FromSeconds(10))).Should().BeTrue();
        await Task.Delay(2000); // past the original 2 s

        handle.IsHeld.Should().BeTrue();
        (await b.Lock.TryAcquireAsync(key, TimeSpan.FromSeconds(5), default)).Should().BeNull();
    }

    [Fact]
    public async Task Released_handle_lets_the_other_in()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString);
        var key = Wait.Key();

        var first = await a.Lock.TryAcquireAsync(key, TimeSpan.FromSeconds(30), default);
        first.Should().NotBeNull();
        await first!.DisposeAsync();

        first.IsHeld.Should().BeFalse();
        await using var second = await b.Lock.TryAcquireAsync(key, TimeSpan.FromSeconds(30), default);
        second.Should().NotBeNull();
    }

    [Fact]
    public async Task Lock_of_a_holder_that_stops_extending_expires_and_cannot_be_extended()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString);
        var key = Wait.Key();

        await using var stale = await a.Lock.TryAcquireAsync(key, TimeSpan.FromMilliseconds(700), default);
        stale.Should().NotBeNull();
        await Task.Delay(1000);

        stale!.IsHeld.Should().BeFalse();
        await using var fresh = await b.Lock.TryAcquireAsync(key, TimeSpan.FromSeconds(30), default);
        fresh.Should().NotBeNull();
        (await stale.ExtendAsync(TimeSpan.FromSeconds(30))).Should().BeFalse();
    }

    [Fact]
    public async Task Disposing_a_stale_handle_does_not_release_the_new_owner()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString);
        var key = Wait.Key();

        var stale = await a.Lock.TryAcquireAsync(key, TimeSpan.FromMilliseconds(500), default);
        stale.Should().NotBeNull();
        await Task.Delay(800);
        await using var fresh = await b.Lock.TryAcquireAsync(key, TimeSpan.FromSeconds(30), default);
        fresh.Should().NotBeNull();

        await stale!.DisposeAsync();

        (await a.Lock.TryAcquireAsync(key, TimeSpan.FromSeconds(30), default)).Should().BeNull();
        fresh!.IsHeld.Should().BeTrue();
    }

    [Fact]
    public async Task Extend_when_validity_runs_out_between_reads_returns_false_without_throwing()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        // A clock that jumps 10 s after its first read (a GC pause between "is it held?" and "how long is left?").
        const long start = 1_000_000_000;
        var reads = 0;
        long Clock() => Interlocked.Increment(ref reads) == 1 ? start : start + (Stopwatch.Frequency * 10);
        var handle = new RedisDistributedLock.RedisLockHandle(
            a.Multiplexer.GetDatabase(), "blocks:lock:" + Wait.Key(), "owner", start + 1000,
            NullLogger.Instance, Clock);

        var extend = () => handle.ExtendAsync(TimeSpan.FromSeconds(5));

        (await extend.Should().NotThrowAsync()).Subject.Should().BeFalse();
        handle.IsHeld.Should().BeFalse();
    }

    [Fact]
    public async Task Lock_value_names_machine_and_process()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        var key = Wait.Key();

        await using var handle = await a.Lock.TryAcquireAsync(key, TimeSpan.FromSeconds(30), default);

        var owner = (string?)await a.Multiplexer.GetDatabase().StringGetAsync("blocks:lock:" + key);
        owner.Should().StartWith($"{Environment.MachineName}:{Environment.ProcessId}:");
    }

    [Fact]
    public async Task AddBlocksDistributed_registers_the_four_services_as_singletons()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Mock.Of<ICacheClient>());

        services.AddBlocksDistributed();
        await using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IDistributedLock>().Should().BeOfType<RedisDistributedLock>();
        provider.GetRequiredService<ILeaderLease>().Should().BeOfType<RedisLeaderLease>();
        provider.GetRequiredService<IDistributedSemaphore>().Should().BeOfType<RedisDistributedSemaphore>();
        provider.GetRequiredService<IClusterSignal>().Should().BeOfType<RedisClusterSignal>();
        provider.GetRequiredService<IDistributedLock>().Should().BeSameAs(provider.GetRequiredService<IDistributedLock>());
    }
}
