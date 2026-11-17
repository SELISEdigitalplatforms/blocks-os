using Api.Composition.Localization;
using Blocks.Distributed;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;

namespace Api.Tests.Localization;

/// <summary>The gate never hangs on Redis: fast failures switch it to a per-instance cap, and it recovers.</summary>
public class DistributedAssistantConcurrencyGateTests
{
    private static readonly AssistantGateOptions Fast = new()
    {
        AttemptTimeout = TimeSpan.FromMilliseconds(400),
        Backoff = TimeSpan.FromMilliseconds(2),
        MaxBackoff = TimeSpan.FromMilliseconds(10),
        ProbeInterval = TimeSpan.FromMilliseconds(150),
        ProbeTimeout = TimeSpan.FromMilliseconds(200),
    };

    /// <summary>A semaphore whose answer the test controls: instant null (Redis down), a permit, or a slow null (cap full).</summary>
    private sealed class FakeSemaphore : IDistributedSemaphore
    {
        public volatile string Mode = "down";
        public int Calls;

        public async Task<IAsyncDisposable?> TryEnterAsync(string name, int limit, TimeSpan timeout, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            switch (Mode)
            {
                case "down":
                    return null;
                case "throws":
                    throw new InvalidOperationException("redis gone");
                case "full":
                    await Task.Delay(timeout, ct);
                    return null;
                default:
                    return new Permit();
            }
        }
    }

    private sealed class Permit : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData("down")]
    [InlineData("throws")]
    public async Task EnterAsync_completes_when_redis_answers_nothing_or_fails_at_once(string mode)
    {
        var gate = new DistributedAssistantConcurrencyGate(new FakeSemaphore { Mode = mode }, options: Fast);

        using var slot = await gate.EnterAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));

        gate.IsDegraded.Should().BeTrue();
    }

    [Fact]
    public async Task While_redis_is_down_the_cap_is_8_per_instance_and_never_blocks_the_ninth_forever()
    {
        var gate = new DistributedAssistantConcurrencyGate(new FakeSemaphore { Mode = "down" }, options: Fast);
        var held = new List<IDisposable>();
        for (var i = 0; i < DistributedAssistantConcurrencyGate.Capacity; i++)
        {
            held.Add(await gate.EnterAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3)));
        }

        var ninth = gate.EnterAsync().AsTask();
        await Task.Delay(300);
        ninth.IsCompleted.Should().BeFalse("the per-instance cap of 8 holds");

        held[0].Dispose();
        using var slot = await ninth.WaitAsync(TimeSpan.FromSeconds(3));
        held.Skip(1).ToList().ForEach(h => h.Dispose());
    }

    [Fact]
    public async Task One_warning_is_logged_when_it_switches()
    {
        var logger = new Mock<ILogger<DistributedAssistantConcurrencyGate>>();
        logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var gate = new DistributedAssistantConcurrencyGate(new FakeSemaphore { Mode = "down" }, logger.Object, Fast);

        for (var i = 0; i < 5; i++)
        {
            using var slot = await gate.EnterAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        }

        logger.Verify(
            l => l.Log(LogLevel.Warning, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), null, It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task It_returns_to_the_shared_gate_when_redis_answers_again()
    {
        var semaphore = new FakeSemaphore { Mode = "down" };
        var gate = new DistributedAssistantConcurrencyGate(semaphore, options: Fast);
        using (await gate.EnterAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3))) { }
        gate.IsDegraded.Should().BeTrue();

        semaphore.Mode = "permit";
        await Task.Delay(250); // past the probe interval
        using (await gate.EnterAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3))) { }

        gate.IsDegraded.Should().BeFalse("the probe got a shared permit");
    }

    /// <summary>
    /// A hung Redis answers a probe with a null at the probe's own timeout, which looks like a full cap. One such probe
    /// counts as "still down"; only a second slow probe null in a row (or a permit) returns the gate to the shared cap.
    /// </summary>
    [Fact]
    public async Task One_probe_null_at_its_timeout_keeps_the_gate_on_the_local_cap()
    {
        var semaphore = new FakeSemaphore { Mode = "down" };
        var gate = new DistributedAssistantConcurrencyGate(semaphore, options: Fast);
        using (await gate.EnterAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3))) { }
        gate.IsDegraded.Should().BeTrue();

        semaphore.Mode = "full"; // a hung Redis: null after the whole probe timeout
        await Task.Delay(250); // past the probe interval
        using (await gate.EnterAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3))) { }
        gate.IsDegraded.Should().BeTrue("a single probe null at its own timeout counts as down");
    }

    [Fact]
    public async Task Two_slow_probe_nulls_in_a_row_return_to_the_shared_cap()
    {
        var semaphore = new FakeSemaphore { Mode = "down" };
        var gate = new DistributedAssistantConcurrencyGate(semaphore, options: Fast);
        using (await gate.EnterAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3))) { }

        semaphore.Mode = "full";
        await Task.Delay(250);
        using (await gate.EnterAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3))) { }
        await Task.Delay(250);
        var waiting = gate.EnterAsync().AsTask();
        await Task.Delay(600); // the second probe (200 ms) answers slowly, then the gate waits on the shared cap
        gate.IsDegraded.Should().BeFalse("two slow probe nulls in a row mean Redis answers and the cap is full");

        semaphore.Mode = "permit";
        using var slot = await waiting.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task A_full_shared_cap_is_waited_for_not_mistaken_for_an_outage()
    {
        var semaphore = new FakeSemaphore { Mode = "full" };
        var gate = new DistributedAssistantConcurrencyGate(semaphore, options: Fast);

        var waiting = gate.EnterAsync().AsTask();
        await Task.Delay(1000); // more than two attempt timeouts of 400 ms
        waiting.IsCompleted.Should().BeFalse("a slow null is the cap being full");
        gate.IsDegraded.Should().BeFalse();

        semaphore.Mode = "permit";
        using var slot = await waiting.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task A_cancelled_caller_stops_waiting_even_when_redis_is_down()
    {
        var gate = new DistributedAssistantConcurrencyGate(new FakeSemaphore { Mode = "down" }, options: Fast);
        for (var i = 0; i < DistributedAssistantConcurrencyGate.Capacity; i++)
        {
            await gate.EnterAsync();
        }

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var act = async () => await gate.EnterAsync(cancellation.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
