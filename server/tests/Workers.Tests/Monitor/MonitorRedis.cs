using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Blocks.Distributed;
using Blocks.Genesis;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monitor.DomainService.AlertRecipients.Services;
using Monitor.DomainService.Health.HealthWorkerService;
using Monitor.DomainService.Health.Services;
using Monitor.DomainService.Monitor.Services;
using Moq;
using StackExchange.Redis;
using Testcontainers.Redis;

namespace Workers.Tests.MonitorHost;

/// <summary>One Redis container for the monitor worker tests (they run one at a time: timing matters).</summary>
public sealed class MonitorRedisFixture : IAsyncLifetime
{
    public RedisContainer Container { get; } = new RedisBuilder("redis:7.4-alpine").Build();

    public string ConnectionString => Container.GetConnectionString();

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();
}

[CollectionDefinition(Name)]
public sealed class MonitorRedisCollection : ICollectionFixture<MonitorRedisFixture>
{
    public const string Name = "Monitor worker redis";
}

/// <summary>
/// One Monitor.Worker "replica": its own <see cref="ConnectionMultiplexer"/> (configured like Genesis
/// <c>RedisClient</c>) behind an <see cref="ICacheClient"/>, the real Blocks.Distributed lease and signal on it, and
/// recording stand-ins for the two loops and the reconciler.
/// </summary>
internal sealed class MonitorReplica : IAsyncDisposable
{
    private MonitorReplica(string name, ConnectionMultiplexer multiplexer, DistributedOptions options, LoopTimeline timeline)
    {
        Name = name;
        Multiplexer = multiplexer;
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.CacheDatabase()).Returns(() => multiplexer.GetDatabase());
        Cache = cache.Object;
        var opts = Options.Create(options);
        var locks = new RedisDistributedLock(Cache, opts, NullLogger<RedisDistributedLock>.Instance);
        Lease = new RedisLeaderLease(locks, opts, NullLogger<RedisLeaderLease>.Instance);
        Signal = new RedisClusterSignal(Cache, opts, NullLogger<RedisClusterSignal>.Instance);
        Scheduler = new RecordingScheduler(name + ":scheduler", timeline);
        HealthChecks = new RecordingHealthChecks(name + ":health", timeline);
        Reconciler = new RecordingReconciler();
        Service = new Monitor.Worker.MonitorLeaderService(
            Lease, Signal, Scheduler, HealthChecks, Reconciler, NullLogger<Monitor.Worker.MonitorLeaderService>.Instance,
            checksRunInStandaloneMonitor: false);
    }

    public string Name { get; }
    public ConnectionMultiplexer Multiplexer { get; }
    public ICacheClient Cache { get; }
    public RedisLeaderLease Lease { get; }
    public RedisClusterSignal Signal { get; }
    public RecordingScheduler Scheduler { get; }
    public RecordingHealthChecks HealthChecks { get; }
    public RecordingReconciler Reconciler { get; }
    public Monitor.Worker.MonitorLeaderService Service { get; }

    public bool RunsBothLoops => Scheduler.Running && HealthChecks.Running;

    public static async Task<MonitorReplica> ConnectAsync(string name, string connectionString, DistributedOptions options, LoopTimeline timeline)
    {
        var config = ConfigurationOptions.Parse(connectionString, true);
        config.AbortOnConnectFail = false;
        config.ConnectRetry = 3;
        var multiplexer = await ConnectionMultiplexer.ConnectAsync(config);
        return new MonitorReplica(name, multiplexer, options, timeline);
    }

    /// <summary>A replica whose Redis is a local port nothing listens on.</summary>
    public static Task<MonitorReplica> ConnectToClosedPortAsync(string name, DistributedOptions options, LoopTimeline timeline)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return ConnectAsync(name, $"127.0.0.1:{port},connectTimeout=1000", options, timeline);
    }

    public async ValueTask DisposeAsync()
    {
        using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            try
            {
                await Service.StopAsync(stop.Token);
            }
            catch (OperationCanceledException)
            {
                // best effort
            }
        }

        Service.Dispose();
        await Multiplexer.DisposeAsync();
    }
}

/// <summary>Every start and stop of every loop, on one clock, to check that two loops never overlap.</summary>
internal sealed class LoopTimeline
{
    private readonly ConcurrentQueue<(string Loop, bool Start, long At)> _events = new();
    private readonly ConcurrentDictionary<string, int> _running = new(StringComparer.Ordinal);
    private int _maxScheduler;
    private int _maxHealth;

    public int MaxConcurrentSchedulers => _maxScheduler;

    public int MaxConcurrentHealthLoops => _maxHealth;

    public IReadOnlyList<(string Loop, bool Start, long At)> Events => [.. _events];

    public void Started(string loop)
    {
        _events.Enqueue((loop, true, Stopwatch.GetTimestamp()));
        var kind = loop.EndsWith(":scheduler", StringComparison.Ordinal) ? "scheduler" : "health";
        var now = _running.AddOrUpdate(kind, 1, (_, n) => n + 1);
        if (kind == "scheduler")
            InterlockedMax(ref _maxScheduler, now);
        else
            InterlockedMax(ref _maxHealth, now);
    }

    public void Stopped(string loop)
    {
        var kind = loop.EndsWith(":scheduler", StringComparison.Ordinal) ? "scheduler" : "health";
        _running.AddOrUpdate(kind, 0, (_, n) => n - 1);
        _events.Enqueue((loop, false, Stopwatch.GetTimestamp()));
    }

    public long? FirstStart(string loop) => Events.Where(e => e.Loop == loop && e.Start).Select(e => (long?)e.At).FirstOrDefault();

    public long? LastStop(string loop) => Events.Where(e => e.Loop == loop && !e.Start).Select(e => (long?)e.At).LastOrDefault();

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }
}

/// <summary>Stands in for <see cref="MonitorSchedulerService"/>: runs until its token is cancelled.</summary>
internal sealed class RecordingScheduler(string loop, LoopTimeline timeline) : IMonitorSchedulerService
{
    private int _running;

    public bool Running => Volatile.Read(ref _running) == 1;

    public int Starts;

    public ConcurrentQueue<long> Reloads { get; } = new();

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Starts);
        timeline.Started(loop);
        Volatile.Write(ref _running, 1);
        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
            timeline.Stopped(loop);
        }
    }

    public Task LoadMonitorsFromDatabaseAsync()
    {
        Reloads.Enqueue(Stopwatch.GetTimestamp());
        return Task.CompletedTask;
    }
}

/// <summary>Stands in for <see cref="HealthCheckService"/> (its loop and its reload are virtual).</summary>
internal sealed class RecordingHealthChecks(string loop, LoopTimeline timeline)
    : HealthCheckService(new HealthQueueManager(), NullLogger<HealthCheckService>.Instance, null!, null!, null!)
{
    private int _running;

    public bool Running => Volatile.Read(ref _running) == 1;

    public int Starts;

    public ConcurrentQueue<long> Reloads { get; } = new();

    public override async Task StartAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Starts);
        timeline.Started(loop);
        Volatile.Write(ref _running, 1);
        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
            timeline.Stopped(loop);
        }
    }

    public override Task LoadMonitorsFromDatabaseAsync()
    {
        Reloads.Enqueue(Stopwatch.GetTimestamp());
        return Task.CompletedTask;
    }
}

internal sealed class RecordingReconciler : IAlertRecipientReconciler
{
    public ConcurrentQueue<long> Calls { get; } = new();

    public Func<Task>? Behaviour { get; set; }

    public Task ReconcileAsync()
    {
        Calls.Enqueue(Stopwatch.GetTimestamp());
        return Behaviour?.Invoke() ?? Task.CompletedTask;
    }
}

internal static class Poll
{
    public static async Task<bool> UntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return true;

            await Task.Delay(20);
        }

        return condition();
    }
}
