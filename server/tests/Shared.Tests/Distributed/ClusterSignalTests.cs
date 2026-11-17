using System.Collections.Concurrent;
using FluentAssertions;

namespace Shared.Tests.Distributed;

[Collection(RedisCollection.Name)]
public sealed class ClusterSignalTests(RedisFixture redis)
{
    private const string _ready = "ready";
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);

    /// <summary>Subscriptions are set up in the background, so publish until the first payload arrives.</summary>
    private static async Task PublishUntilReceivedAsync(RedisNode publisher, string channel, params ConcurrentQueue<string>[] received)
    {
        var deadline = DateTime.UtcNow + _patience;
        while (received.Any(r => r.IsEmpty) && DateTime.UtcNow < deadline)
        {
            await publisher.Signal.PublishAsync(channel, _ready);
            await Wait.UntilAsync(() => received.All(r => !r.IsEmpty), TimeSpan.FromMilliseconds(100));
        }

        received.Should().AllSatisfy(r => r.Should().NotBeEmpty("the subscription should come up"));
    }

    /// <summary>What arrived, minus the "ready" probes.</summary>
    private static List<string> Real(ConcurrentQueue<string> received) => received.Where(p => p != _ready).ToList();

    [Fact]
    public async Task Signal_published_on_one_multiplexer_is_received_by_the_other()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString);
        var channel = Wait.Key();
        var received = new ConcurrentQueue<string>();
        using var subscription = b.Signal.Subscribe(channel, payload =>
        {
            received.Enqueue(payload);
            return Task.CompletedTask;
        });
        await PublishUntilReceivedAsync(a, channel, received);

        await a.Signal.PublishAsync(channel, "config-changed:42");

        (await Wait.UntilAsync(() => Real(received).Count > 0, TimeSpan.FromSeconds(5))).Should().BeTrue();
        Real(received).Should().Equal("config-changed:42");
    }

    [Fact]
    public async Task Payloads_reach_the_handler_one_at_a_time_in_order()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString);
        var channel = Wait.Key();
        var received = new ConcurrentQueue<string>();
        var concurrency = new Concurrency();
        using var subscription = b.Signal.Subscribe(channel, async payload =>
        {
            concurrency.Enter();
            await Task.Delay(5);
            received.Enqueue(payload);
            concurrency.Exit();
        });
        await PublishUntilReceivedAsync(a, channel, received);

        var expected = Enumerable.Range(0, 20).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        foreach (var payload in expected)
        {
            await a.Signal.PublishAsync(channel, payload);
        }

        (await Wait.UntilAsync(() => Real(received).Count >= expected.Count, TimeSpan.FromSeconds(5))).Should().BeTrue();
        Real(received).Should().Equal(expected);
        concurrency.Max.Should().Be(1);
    }

    [Fact]
    public async Task Handler_exception_does_not_end_the_subscription()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString);
        var channel = Wait.Key();
        var received = new ConcurrentQueue<string>();
        using var subscription = b.Signal.Subscribe(channel, payload =>
        {
            received.Enqueue(payload);
            return payload == "bad" ? throw new InvalidOperationException("handler failed") : Task.CompletedTask;
        });
        await PublishUntilReceivedAsync(a, channel, received);

        await a.Signal.PublishAsync(channel, "bad");
        await a.Signal.PublishAsync(channel, "good");

        (await Wait.UntilAsync(() => Real(received).Count >= 2, TimeSpan.FromSeconds(5))).Should().BeTrue();
        Real(received).Should().Equal("bad", "good");
    }

    [Fact]
    public async Task Disposed_subscription_receives_nothing_more()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString);
        var channel = Wait.Key();
        var received = new ConcurrentQueue<string>();
        var subscription = b.Signal.Subscribe(channel, payload =>
        {
            received.Enqueue(payload);
            return Task.CompletedTask;
        });
        await PublishUntilReceivedAsync(a, channel, received);

        subscription.Dispose();
        await Task.Delay(200);
        await a.Signal.PublishAsync(channel, "late");
        await Task.Delay(500);

        Real(received).Should().BeEmpty();
    }

    [Fact]
    public async Task Disposing_one_subscription_keeps_another_on_the_same_channel()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString);
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString);
        var channel = Wait.Key();
        var first = new ConcurrentQueue<string>();
        var second = new ConcurrentQueue<string>();
        var subscriptionA = b.Signal.Subscribe(channel, p => { first.Enqueue(p); return Task.CompletedTask; });
        using var subscriptionB = b.Signal.Subscribe(channel, p => { second.Enqueue(p); return Task.CompletedTask; });
        await PublishUntilReceivedAsync(a, channel, first, second);

        subscriptionA.Dispose();
        await Task.Delay(200);
        await a.Signal.PublishAsync(channel, "after");

        (await Wait.UntilAsync(() => Real(second).Count > 0, TimeSpan.FromSeconds(5))).Should().BeTrue();
        await Task.Delay(200);
        Real(second).Should().Equal("after");
        Real(first).Should().BeEmpty();
    }
}
