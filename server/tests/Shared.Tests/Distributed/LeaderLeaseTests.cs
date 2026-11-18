using System.Diagnostics;
using Blocks.Distributed;
using FluentAssertions;

namespace Shared.Tests.Distributed;

[Collection(RedisCollection.Name)]
public sealed class LeaderLeaseTests(RedisFixture redis)
{
    /// <summary>Lease ttl for the tests. Renewal has ttl/3 of slack before the work is stopped, so on a busy CI
    /// runner (2 vCPU, other test assemblies in parallel) a 2 s ttl lost the lease now and then; 5 s leaves 1.7 s.</summary>
    internal static readonly TimeSpan Ttl = TimeSpan.FromSeconds(5);

    internal static DistributedOptions Options() => new() { LeaderLeaseTtl = Ttl };

    [Fact]
    public async Task Only_one_instance_runs_the_work_at_a_time()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString, Options());
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString, Options());
        var name = Wait.Key();
        var shared = new Concurrency();
        var workA = new LeaderWork(shared);
        var workB = new LeaderWork(shared);
        using var cts = new CancellationTokenSource();

        var runA = a.Lease.RunWhileLeaderAsync(name, workA.RunAsync, cts.Token);
        var runB = b.Lease.RunWhileLeaderAsync(name, workB.RunAsync, cts.Token);
        await Task.Delay(Ttl * 2); // six renewals

        // Safety, strict: the two never run the work at the same time.
        shared.Max.Should().Be(1, "two instances must never run the leader work at the same time");
        // Liveness, tolerant: someone leads. A renewal that comes too late (a starved runner) gives the lease up
        // before it can expire and the other instance takes over, so a second start is allowed.
        (workA.Starts + workB.Starts).Should().BeGreaterThanOrEqualTo(1);
        await cts.CancelAsync();
        await Task.WhenAll(runA, runB).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Lease_fails_over_to_the_second_instance_within_two_ttl_after_the_first_dies()
    {
        var a = await RedisNode.ConnectAsync(redis.ConnectionString, Options());
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString, Options());
        var name = Wait.Key();
        var workA = new LeaderWork();
        var workB = new LeaderWork();
        using var cts = new CancellationTokenSource();

        var runA = a.Lease.RunWhileLeaderAsync(name, workA.RunAsync, cts.Token);
        await workA.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var runB = b.Lease.RunWhileLeaderAsync(name, workB.RunAsync, cts.Token);
        await Task.Delay(Ttl * 1.5);
        workB.Starts.Should().Be(0, "the first instance keeps renewing");

        // The first instance dies: its connection is gone and it never releases the lease.
        var clock = Stopwatch.StartNew();
        await a.DisposeAsync();

        await workB.Started.Task.WaitAsync(Ttl * 3);
        clock.Elapsed.Should().BeLessThan(Ttl * 2);
        await workA.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(1));
        await cts.CancelAsync();
        await Task.WhenAll(runA, runB).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Stopping_the_leader_releases_the_lease_at_once()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString, Options());
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString, Options());
        var name = Wait.Key();
        var workA = new LeaderWork();
        var workB = new LeaderWork();
        using var ctsA = new CancellationTokenSource();
        using var ctsB = new CancellationTokenSource();

        var runA = a.Lease.RunWhileLeaderAsync(name, workA.RunAsync, ctsA.Token);
        await workA.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var runB = b.Lease.RunWhileLeaderAsync(name, workB.RunAsync, ctsB.Token);
        await Task.Delay(200);

        var clock = Stopwatch.StartNew();
        await ctsA.CancelAsync();
        await runA.WaitAsync(TimeSpan.FromSeconds(5));
        await workB.Started.Task.WaitAsync(Ttl * 2);

        clock.Elapsed.Should().BeLessThan(Ttl);
        await ctsB.CancelAsync();
        await runB.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Work_that_completes_ends_the_run_and_frees_the_lease()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString, Options());
        var name = Wait.Key();
        var calls = 0;

        await a.Lease.RunWhileLeaderAsync(name, _ => { calls++; return Task.CompletedTask; }, default)
            .WaitAsync(TimeSpan.FromSeconds(5));
        await a.Lease.RunWhileLeaderAsync(name, _ => { calls++; return Task.CompletedTask; }, default)
            .WaitAsync(Ttl / 2);

        calls.Should().Be(2);
    }

    [Fact]
    public async Task Work_exception_is_rethrown_after_the_lease_is_released()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString, Options());
        var name = Wait.Key();

        var run = () => a.Lease.RunWhileLeaderAsync(name, _ => throw new InvalidOperationException("boom"), default);

        await run.Should().ThrowAsync<InvalidOperationException>().WithMessage("boom");
        await a.Lease.RunWhileLeaderAsync(name, _ => Task.CompletedTask, default).WaitAsync(Ttl / 2);
    }

    [Fact]
    public async Task Cancelled_before_leadership_returns_without_running_the_work()
    {
        await using var a = await RedisNode.ConnectAsync(redis.ConnectionString, Options());
        await using var b = await RedisNode.ConnectAsync(redis.ConnectionString, Options());
        var name = Wait.Key();
        var workA = new LeaderWork();
        var workB = new LeaderWork();
        using var ctsA = new CancellationTokenSource();
        using var ctsB = new CancellationTokenSource();
        var runA = a.Lease.RunWhileLeaderAsync(name, workA.RunAsync, ctsA.Token);
        await workA.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var runB = b.Lease.RunWhileLeaderAsync(name, workB.RunAsync, ctsB.Token);
        await Task.Delay(300);
        await ctsB.CancelAsync();

        await runB.WaitAsync(TimeSpan.FromSeconds(2));
        workB.Starts.Should().Be(0);
        await ctsA.CancelAsync();
        await runA.WaitAsync(TimeSpan.FromSeconds(5));
    }
}

internal sealed class Concurrency
{
    private int _running;
    private int _max;

    public int Max => Volatile.Read(ref _max);

    public void Enter()
    {
        var now = Interlocked.Increment(ref _running);
        int seen;
        while (now > (seen = Volatile.Read(ref _max)) && Interlocked.CompareExchange(ref _max, now, seen) != seen)
        {
        }
    }

    public void Exit() => Interlocked.Decrement(ref _running);
}

/// <summary>Leader work that runs until its token is cancelled and records when it starts and stops.</summary>
internal sealed class LeaderWork(Concurrency? shared = null)
{
    private int _starts;

    public int Starts => Volatile.Read(ref _starts);

    /// <summary>Stopwatch timestamp at which the last term's work stopped (0 until then).</summary>
    public long StoppedAt { get; private set; }

    public TaskCompletionSource Started { get; private set; } = NewSignal();

    public TaskCompletionSource Cancelled { get; private set; } = NewSignal();

    /// <summary>Re-arms <see cref="Started"/> and <see cref="Cancelled"/> for the next term.</summary>
    public void Reset()
    {
        Started = NewSignal();
        Cancelled = NewSignal();
    }

    public async Task RunAsync(CancellationToken token)
    {
        Interlocked.Increment(ref _starts);
        shared?.Enter();
        Started.TrySetResult();
        try
        {
            await Task.Delay(Timeout.Infinite, token);
        }
        finally
        {
            shared?.Exit();
            StoppedAt = Stopwatch.GetTimestamp();
            Cancelled.TrySetResult();
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
