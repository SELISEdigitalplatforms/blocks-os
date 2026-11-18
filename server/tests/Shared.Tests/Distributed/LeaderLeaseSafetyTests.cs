using System.Diagnostics;
using Blocks.Distributed;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Shared.Tests.Distributed;

/// <summary>
/// Lease safety against a fake lock whose timing the test controls: the work must stop before the lock can expire,
/// however late the take or extend answers came. The lease aims to stop it a margin (ttl/3) early; the assertions
/// check only the expiry itself, so a late timer on a busy runner does not fail them, while a deadline counted from
/// the answer instead of the send (or no margin at all) still does.
/// </summary>
[Collection(RedisCollection.Name)] // timing-sensitive: run with the other Distributed tests, one at a time
public sealed class LeaderLeaseSafetyTests
{
    private static readonly TimeSpan _ttl = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan _margin = _ttl / 3;

    private static RedisLeaderLease Lease(FakeLock locks) =>
        new(locks, Options.Create(new DistributedOptions { LeaderLeaseTtl = _ttl }), NullLogger<RedisLeaderLease>.Instance);

    [Fact]
    public async Task Work_does_not_start_when_the_taken_lock_has_less_than_the_margin_left()
    {
        var locks = new FakeLock { ReportedRemaining = _margin / 2 };
        var work = new LeaderWork();
        using var cts = new CancellationTokenSource(_ttl);

        await Lease(locks).RunWhileLeaderAsync("lease", work.RunAsync, cts.Token).WaitAsync(_ttl * 3);

        work.Starts.Should().Be(0);
        locks.Acquires.Should().BeGreaterThan(1, "it gives the handle back and tries again");
        locks.Handles.Should().OnlyContain(h => h.Disposed);
    }

    [Fact]
    public async Task Late_take_answer_cancels_the_work_a_margin_before_the_lock_expires()
    {
        // Every take answers at half the ttl and no extend ever answers: the lock expires at take-sent + ttl.
        var locks = new FakeLock { TakeDelay = _ttl / 2, ExtendHangs = true };
        var work = new LeaderWork();
        using var cts = new CancellationTokenSource();
        var run = Lease(locks).RunWhileLeaderAsync("lease", work.RunAsync, cts.Token);

        await work.Started.Task.WaitAsync(_ttl * 3);
        await work.Cancelled.Task.WaitAsync(_ttl * 2);
        // Measured from the take that started this term (a starved runner may have given an earlier one back).
        var stoppedAfterTakeSent = Stopwatch.GetElapsedTime(locks.LastTakeSent, work.StoppedAt);

        // A deadline counted from the answer instead would stop it at ttl/2 + ttl - margin, past the expiry.
        stoppedAfterTakeSent.Should().BeLessThan(_ttl, "the work must stop before the lock can expire");
        await cts.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Slow_extend_answer_still_leaves_a_margin_before_the_lock_expires()
    {
        // The first extend answers just inside its ttl/3 bound; later extends never answer. The lock then expires
        // at that extend's send time + ttl.
        var locks = new FakeLock { FirstExtendDelay = _ttl / 3.5, ExtendHangsAfterFirst = true };
        var work = new LeaderWork();
        using var cts = new CancellationTokenSource();
        var run = Lease(locks).RunWhileLeaderAsync("lease", work.RunAsync, cts.Token);

        await work.Started.Task.WaitAsync(_ttl);
        await work.Cancelled.Task.WaitAsync(_ttl * 3);

        locks.FirstExtendSent.Should().BeGreaterThan(0);
        Stopwatch.GetElapsedTime(locks.FirstExtendSent, work.StoppedAt)
            .Should().BeLessThan(_ttl, "the work must stop before the extended lock can expire");
        await cts.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Work_exception_is_kept_when_renewal_also_fails()
    {
        var locks = new FakeLock { ExtendThrows = new InvalidOperationException("renewal bug") };
        using var cts = new CancellationTokenSource();

        var run = () => Lease(locks).RunWhileLeaderAsync(
            "lease",
            async token =>
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                catch (OperationCanceledException)
                {
                    throw new FormatException("work failed while stopping");
                }
            },
            cts.Token);

        await run.Should().ThrowAsync<FormatException>().WithMessage("work failed while stopping");
    }
}

/// <summary>An <see cref="IDistributedLock"/> whose answers the test times.</summary>
internal sealed class FakeLock : IDistributedLock
{
    private int _acquires;
    private int _extends;

    public TimeSpan? ReportedRemaining { get; init; }
    public TimeSpan TakeDelay { get; init; }
    public TimeSpan FirstExtendDelay { get; init; }
    public bool ExtendHangs { get; init; }
    public bool ExtendHangsAfterFirst { get; init; }
    public Exception? ExtendThrows { get; init; }

    public int Acquires => Volatile.Read(ref _acquires);
    public long LastTakeSent { get; private set; }
    public long FirstExtendSent { get; private set; }
    public List<FakeHandle> Handles { get; } = [];

    public async Task<ILockHandle?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct)
    {
        Interlocked.Increment(ref _acquires);
        LastTakeSent = Stopwatch.GetTimestamp();
        await Task.Delay(TakeDelay, ct);

        var handle = new FakeHandle(this);
        lock (Handles)
        {
            Handles.Add(handle);
        }

        return handle;
    }

    internal async Task<bool> ExtendAsync()
    {
        if (ExtendThrows is not null)
        {
            throw ExtendThrows;
        }

        var call = Interlocked.Increment(ref _extends);
        if (ExtendHangs || (ExtendHangsAfterFirst && call > 1))
        {
            await Task.Delay(Timeout.Infinite);
        }

        if (call == 1)
        {
            FirstExtendSent = Stopwatch.GetTimestamp();
            await Task.Delay(FirstExtendDelay);
        }

        return true;
    }

    internal sealed class FakeHandle(FakeLock owner) : ILockHandle, ILockValidity
    {
        public bool Disposed { get; private set; }

        public bool IsHeld => !Disposed;

        public TimeSpan RemainingValidity => owner.ReportedRemaining ?? TimeSpan.MaxValue;

        public Task<bool> ExtendAsync(TimeSpan ttl) => owner.ExtendAsync();

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
