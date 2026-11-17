using System.Diagnostics;
using Blocks.Distributed;
using Localization.DomainService.Services;
using Microsoft.Extensions.Logging;

namespace Api.Composition.Localization;

/// <summary>Timings of <see cref="DistributedAssistantConcurrencyGate"/>; the defaults are the production values.</summary>
public sealed record AssistantGateOptions
{
    /// <summary>How long one attempt waits for a shared permit.</summary>
    public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Consecutive fast failures (a null or an exception long before <see cref="AttemptTimeout"/>) that mean "Redis is unavailable".</summary>
    public int FailuresBeforeLocal { get; init; } = 3;

    /// <summary>First pause after a fast failure; doubled for each further one, up to <see cref="MaxBackoff"/>.</summary>
    public TimeSpan Backoff { get; init; } = TimeSpan.FromMilliseconds(50);

    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>While on the local cap, Redis is tried again this often.</summary>
    public TimeSpan ProbeInterval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a probe waits for a shared permit. A null at (or near) this timeout is ambiguous: a hung Redis
    /// answers the same way as a full cap. One counts as "still down"; two in a row return the gate to the shared cap.</summary>
    public TimeSpan ProbeTimeout { get; init; } = TimeSpan.FromSeconds(2);
}

/// <summary>
/// <see cref="IAssistantConcurrencyGate"/> over <see cref="IDistributedSemaphore"/>: the cap on Azure OpenAI calls
/// (<see cref="Name"/>, <see cref="Capacity"/> permits) is shared by every replica of the Api and of
/// Localization.Worker (design §8), where the in-package default holds it inside one process.
/// <para>
/// This file is compiled into the Api and into Localization.Worker (one source, so the two hosts cannot drift); the
/// driver package has no dependency on <c>Blocks.Distributed</c>.
/// </para>
/// <para>
/// <see cref="IDistributedSemaphore.TryEnterAsync"/> answers <see langword="null"/> when no permit became free in time or
/// when Redis is unavailable; the latter comes back at once. The gate waits like the in-process semaphore while the cap is
/// merely full. After <see cref="AssistantGateOptions.FailuresBeforeLocal"/> fast failures in a row it takes Redis as
/// unavailable and switches to a per-instance <see cref="SemaphoreSlim"/> of <see cref="Capacity"/>: during the outage
/// the cap is 8 per instance, never a hang. One warning is logged on the switch. It probes Redis about every
/// <see cref="AssistantGateOptions.ProbeInterval"/> and returns to the shared gate when a probe gets a permit, or after two
/// slow probe nulls in a row (one alone may be a hung Redis timing out).
/// </para>
/// </summary>
public sealed class DistributedAssistantConcurrencyGate : IAssistantConcurrencyGate, IDisposable
{
    public const string Name = "localization:azure-openai";
    public const int Capacity = 8;

    private readonly IDistributedSemaphore _semaphore;
    private readonly ILogger? _logger;
    private readonly AssistantGateOptions _options;
    private readonly SemaphoreSlim _local = new(Capacity, Capacity);
    private readonly object _stateLock = new();
    private bool _degraded;
    private long _nextProbeTicks;
    private int _slowProbeNulls;

    /// <summary>Slow probe nulls in a row (each at the probe's own timeout) before the gate trusts the shared cap again.</summary>
    internal const int SlowProbeNullsBeforeShared = 2;

    public DistributedAssistantConcurrencyGate(
        IDistributedSemaphore semaphore, ILogger<DistributedAssistantConcurrencyGate>? logger = null, AssistantGateOptions? options = null)
    {
        _semaphore = semaphore;
        _logger = logger;
        _options = options ?? new AssistantGateOptions();
    }

    /// <summary>True while Redis is taken as unavailable and the per-instance cap is in use.</summary>
    public bool IsDegraded
    {
        get { lock (_stateLock) { return _degraded; } }
    }

    public async ValueTask<IDisposable> EnterAsync(CancellationToken cancellationToken = default)
    {
        var failures = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var probing = false;
            lock (_stateLock)
            {
                if (_degraded)
                {
                    if (Stopwatch.GetTimestamp() < _nextProbeTicks)
                    {
                        goto Local;
                    }

                    probing = true;
                    _nextProbeTicks = Stopwatch.GetTimestamp() + ToTicks(_options.ProbeInterval);
                }
            }

            var timeout = probing ? _options.ProbeTimeout : _options.AttemptTimeout;
            var started = Stopwatch.GetTimestamp();
            IAsyncDisposable? permit = null;
            var failed = false;
            try
            {
                permit = await _semaphore.TryEnterAsync(Name, Capacity, timeout, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                failed = true;
            }

            if (permit is not null)
            {
                MarkAvailable();
                return new SharedSlot(permit);
            }

            var fast = failed || Stopwatch.GetElapsedTime(started) < timeout / 2;
            if (probing)
            {
                // A hung Redis also answers a probe with a null at the probe's own timeout, which looks like a full cap.
                // One such null counts as "still down"; only a second slow probe null in a row is taken as Redis
                // answering with the cap full. A fast null or an exception resets the count.
                bool answering;
                lock (_stateLock)
                {
                    _slowProbeNulls = fast ? 0 : _slowProbeNulls + 1;
                    answering = _slowProbeNulls >= SlowProbeNullsBeforeShared;
                }

                if (!answering)
                {
                    goto Local; // still down; the next probe is scheduled
                }

                MarkAvailable();
                failures = 0;
                continue;
            }

            if (!fast)
            {
                // Redis answered: the shared cap is simply full. Keep waiting for it.
                MarkAvailable();
                failures = 0;
                continue;
            }

            failures++;
            if (failures >= _options.FailuresBeforeLocal)
            {
                MarkDegraded();
                goto Local;
            }

            var pause = TimeSpan.FromTicks(Math.Min(_options.MaxBackoff.Ticks, _options.Backoff.Ticks << (failures - 1)));
            await Task.Delay(pause, cancellationToken).ConfigureAwait(false);
            continue;

        Local:
            await _local.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new LocalSlot(_local);
        }
    }

    public void Dispose() => _local.Dispose();

    private static long ToTicks(TimeSpan span) => (long)(span.TotalSeconds * Stopwatch.Frequency);

    private void MarkDegraded()
    {
        lock (_stateLock)
        {
            if (_degraded)
            {
                return;
            }

            _degraded = true;
            _slowProbeNulls = 0;
            _nextProbeTicks = Stopwatch.GetTimestamp() + ToTicks(_options.ProbeInterval);
        }

        _logger?.LogWarning(
            "Redis is unavailable for the Azure OpenAI cap '{Name}'; using a per-instance cap of {Capacity} until it answers again.",
            Name, Capacity);
    }

    private void MarkAvailable()
    {
        lock (_stateLock)
        {
            if (!_degraded)
            {
                return;
            }

            _degraded = false;
            _slowProbeNulls = 0;
        }

        _logger?.LogInformation("Redis answers again; the Azure OpenAI cap '{Name}' is shared again.", Name);
    }

    private sealed class SharedSlot(IAsyncDisposable permit) : IDisposable
    {
        private IAsyncDisposable? _permit = permit;

        // Giving the permit back is a Redis call; fire it off the call's path, the permit also expires on its own.
        public void Dispose()
        {
            var permit = Interlocked.Exchange(ref _permit, null);
            if (permit is not null)
            {
                _ = permit.DisposeAsync().AsTask().ContinueWith(static _ => { }, TaskScheduler.Default);
            }
        }
    }

    private sealed class LocalSlot(SemaphoreSlim semaphore) : IDisposable
    {
        private SemaphoreSlim? _semaphore = semaphore;

        public void Dispose() => Interlocked.Exchange(ref _semaphore, null)?.Release();
    }
}
