using Blocks.Distributed;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Monitor.DomainService.AlertRecipients.Services;
using Monitor.DomainService.Health.HealthWorkerService;
using Monitor.DomainService.Health.Services;
using Monitor.DomainService.Monitor.Services;
using Monitor.DomainService.Shared.Entity;
using Monitor.Worker;
using Monitor.Worker.Consumers;
using Moq;
using StackExchange.Redis;

namespace Workers.Tests.MonitorHost;

/// <summary>
/// Moved from the old <c>XUnitTest/Worker/MonitorConsumerTests.cs</c>. The old consumer reconciled and reloaded in the
/// process that took the message; now any replica takes it and publishes <c>monitor:config-changed</c>, and the
/// leader (<see cref="MonitorLeaderService"/>) reconciles and reloads. The reload tests below are the old consumer
/// tests, run against the leader's reload; the scheduler-worker tests run against the leader service.
/// </summary>
public class MonitorConfigurationUpdateConsumerTests
{
    private readonly Mock<IClusterSignal> _signal = new();

    private MonitorConfigurationUpdateConsumer CreateSut() =>
        new(_signal.Object, NullLogger<MonitorConfigurationUpdateConsumer>.Instance);

    [Fact]
    public async Task Consume_PublishesTheConfigChangedSignal()
    {
        await CreateSut().Consume(new MonitorConfigurationUpdateQueue { MonitorId = "m1" });

        _signal.Verify(s => s.PublishAsync("monitor:config-changed", "m1"), Times.Once);
    }

    [Fact]
    public async Task Consume_WhenRedisIsDown_DoesNotThrow()
    {
        // The leader's poll (every 600 s) still picks the change up; the message is not retried, as before.
        _signal.Setup(s => s.PublishAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down"));

        var act = async () => await CreateSut().Consume(new MonitorConfigurationUpdateQueue { MonitorId = "m1" });

        await act.Should().NotThrowAsync();
    }
}

public class MonitorLeaderReloadTests
{
    private readonly Mock<IMonitorSchedulerService> _scheduler = new();
    private readonly Mock<IAlertRecipientReconciler> _reconciler = new();
    private readonly Mock<HealthCheckService> _healthChecks = new(
        new HealthQueueManager(), NullLogger<HealthCheckService>.Instance, null!, null!, null!, 10);
    private readonly List<string> _calls = [];

    public MonitorLeaderReloadTests()
    {
        _reconciler.Setup(r => r.ReconcileAsync()).Callback(() => _calls.Add("reconcile")).Returns(Task.CompletedTask);
        _scheduler.Setup(s => s.LoadMonitorsFromDatabaseAsync()).Callback(() => _calls.Add("reload")).Returns(Task.CompletedTask);
        _healthChecks.Setup(h => h.LoadMonitorsFromDatabaseAsync()).Callback(() => _calls.Add("health")).Returns(Task.CompletedTask);
    }

    private MonitorLeaderService CreateSut(ILeaderLease? lease = null) =>
        new(lease ?? new AlwaysLeader(), Mock.Of<IClusterSignal>(), _scheduler.Object, _healthChecks.Object, _reconciler.Object,
            NullLogger<MonitorLeaderService>.Instance, checksRunInStandaloneMonitor: false);

    [Fact]
    public async Task Reload_TriggersSchedulerReload()
    {
        await CreateSut().ReloadAsync();

        _scheduler.Verify(s => s.LoadMonitorsFromDatabaseAsync(), Times.Once);
        _healthChecks.Verify(h => h.LoadMonitorsFromDatabaseAsync(), Times.Once);
    }

    [Fact]
    public async Task Reload_ReconcilesAlertRecipientsBeforeTheReload()
    {
        // H18 / E13: a monitor blocks-release inserted gets its "All monitors" people before the reload schedules it.
        await CreateSut().ReloadAsync();

        _calls.Should().Equal("reconcile", "reload", "health");
    }

    [Fact]
    public async Task Reload_WhenReconcileThrows_StillReloads()
    {
        // C24: a reconciliation failure is logged and the existing reload still runs.
        _reconciler.Setup(r => r.ReconcileAsync()).ThrowsAsync(new InvalidOperationException("kv down"));

        await CreateSut().ReloadAsync();

        _scheduler.Verify(s => s.LoadMonitorsFromDatabaseAsync(), Times.Once);
    }

    [Fact]
    public async Task Reload_WhenReloadThrows_DoesNotPropagate()
    {
        _scheduler.Setup(s => s.LoadMonitorsFromDatabaseAsync()).ThrowsAsync(new Exception("boom"));

        var act = async () => await CreateSut().ReloadAsync();

        await act.Should().NotThrowAsync();
        _healthChecks.Verify(h => h.LoadMonitorsFromDatabaseAsync(), Times.Once, "one failing reload does not skip the other");
    }

    [Fact]
    public async Task ExecuteAsync_AsLeader_StartsScheduler()
    {
        var started = new TaskCompletionSource();
        _scheduler.Setup(s => s.StartAsync(It.IsAny<CancellationToken>()))
            .Callback(() => started.TrySetResult())
            .Returns<CancellationToken>(ct => Task.Delay(Timeout.Infinite, ct));
        _healthChecks.Setup(h => h.StartAsync(It.IsAny<CancellationToken>()))
            .Returns<CancellationToken>(ct => Task.Delay(Timeout.Infinite, ct));
        using var service = CreateSut();

        await service.StartAsync(CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await service.StopAsync(CancellationToken.None);

        _scheduler.Verify(s => s.StartAsync(It.IsAny<CancellationToken>()), Times.Once);
        _healthChecks.Verify(h => h.StartAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_WhenSchedulerCancelled_SwallowsOperationCanceled()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        _scheduler.Setup(s => s.StartAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new OperationCanceledException(cts.Token));
        _healthChecks.Setup(h => h.StartAsync(It.IsAny<CancellationToken>()))
            .Returns<CancellationToken>(ct => Task.Delay(Timeout.Infinite, ct));
        using var service = CreateSut();

        var act = async () =>
        {
            await service.StartAsync(cts.Token);
            await service.StopAsync(CancellationToken.None);
        };

        await act.Should().NotThrowAsync();
    }

    /// <summary>A lease that is always held (no Redis): runs the work at once with the caller's token.</summary>
    private sealed class AlwaysLeader : ILeaderLease
    {
        public Task RunWhileLeaderAsync(string name, Func<CancellationToken, Task> work, CancellationToken ct) => work(ct);
    }
}
