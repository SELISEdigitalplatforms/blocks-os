using System.Diagnostics;
using Blocks.Distributed;
using FluentAssertions;

namespace Shared.Tests.Distributed;

[Collection(RedisCollection.Name)]
public sealed class DistributedSemaphoreTests(RedisFixture redis)
{
    private static readonly TimeSpan _short = TimeSpan.FromMilliseconds(300);

    /// <summary>Permit ttl for the expiry tests. Renewal runs every ttl/3, so a 1 s ttl lapsed whenever a busy CI
    /// runner delayed one renewal by about 0.6 s; 3 s leaves 2 s.</summary>
    private static readonly TimeSpan _permitTtl = TimeSpan.FromSeconds(3);

    [Fact]
    public async Task Limit_two_admits_two_of_three_across_two_multiplexers()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString);
        var name = Wait.Key();

        var first = await a.Semaphore.TryEnterAsync(name, 2, _short, default);
        var second = await b.Semaphore.TryEnterAsync(name, 2, _short, default);
        var third = await a.Semaphore.TryEnterAsync(name, 2, _short, default);
        var fourth = await b.Semaphore.TryEnterAsync(name, 2, _short, default);

        first.Should().NotBeNull();
        second.Should().NotBeNull();
        third.Should().BeNull();
        fourth.Should().BeNull();
        await first!.DisposeAsync();
        await second!.DisposeAsync();
    }

    [Fact]
    public async Task Released_permit_admits_a_waiter_on_another_multiplexer()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString);
        var name = Wait.Key();
        var held = await a.Semaphore.TryEnterAsync(name, 1, _short, default);
        held.Should().NotBeNull();

        var waiter = b.Semaphore.TryEnterAsync(name, 1, TimeSpan.FromSeconds(5), default);
        await Task.Delay(300);
        waiter.IsCompleted.Should().BeFalse();
        await held!.DisposeAsync();

        var permit = await waiter.WaitAsync(TimeSpan.FromSeconds(2));
        permit.Should().NotBeNull();
        await permit!.DisposeAsync();
    }

    [Fact]
    public async Task Permit_of_a_holder_that_died_frees_itself_after_the_permit_ttl()
    {
        var options = new DistributedOptions { SemaphorePermitTtl = _permitTtl };
        var a = await RedisNode.ConnectAsync(redis.ConnectionString, options);
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString, options);
        var name = Wait.Key();
        (await a.Semaphore.TryEnterAsync(name, 1, _short, default)).Should().NotBeNull();

        // The holder dies without releasing: no release, no renewal.
        await a.DisposeAsync();
        var clock = Stopwatch.StartNew();
        var permit = await b.Semaphore.TryEnterAsync(name, 1, _permitTtl * 2, default);

        permit.Should().NotBeNull();
        clock.Elapsed.Should().BeLessThan(_permitTtl * 1.5);
        await permit!.DisposeAsync();
    }

    [Fact]
    public async Task Held_permit_is_renewed_past_its_ttl()
    {
        var options = new DistributedOptions { SemaphorePermitTtl = _permitTtl };
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString, options);
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString, options);
        var name = Wait.Key();
        var held = await a.Semaphore.TryEnterAsync(name, 1, _short, default);
        held.Should().NotBeNull();

        var other = await b.Semaphore.TryEnterAsync(name, 1, _permitTtl * 1.5, default);

        other.Should().BeNull("the holder renews its permit while it holds it");
        await held!.DisposeAsync();
    }

    [Fact]
    public async Task Semaphore_key_does_not_outlive_its_permits()
    {
        var options = new DistributedOptions { SemaphorePermitTtl = TimeSpan.FromSeconds(30) };
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString, options);
        var name = Wait.Key();
        var held = await a.Semaphore.TryEnterAsync(name, 3, _short, default);

        var ttl = await a.Multiplexer.GetDatabase().KeyTimeToLiveAsync("blocks:semaphore:" + name);
        ttl.Should().NotBeNull();
        ttl!.Value.Should().BeGreaterThan(TimeSpan.FromSeconds(20)).And.BeLessThanOrEqualTo(TimeSpan.FromSeconds(30));
        await held!.DisposeAsync();
        (await a.Multiplexer.GetDatabase().SortedSetLengthAsync("blocks:semaphore:" + name)).Should().Be(0);
    }

    [Fact]
    public async Task Cancelled_wait_throws_operation_cancelled()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        var name = Wait.Key();
        var held = await a.Semaphore.TryEnterAsync(name, 1, _short, default);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var enter = () => a.Semaphore.TryEnterAsync(name, 1, TimeSpan.FromSeconds(10), cts.Token);

        await enter.Should().ThrowAsync<OperationCanceledException>();
        await held!.DisposeAsync();
    }
}
