using System.Collections.Concurrent;
using Blocks.Distributed;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Monitor.DomainService.Alert.Services;
using Monitor.DomainService.AlertRecipients.Services;
using Monitor.DomainService.Health.Services;
using Monitor.DomainService.Monitor.Services;
using Monitor.Worker;

namespace Workers.Tests.MonitorHost;

/// <summary>
/// <see cref="MonitorChecksSwitch"/>: with the checks in the standalone service the leader starts no loop and only
/// updates the alert recipients. No Redis: the lease and the signal are in-memory stand-ins.
/// </summary>
public sealed class MonitorChecksSwitchTests : IDisposable
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _never = TimeSpan.FromHours(1);

    private readonly FakeLease _lease = new();
    private readonly FakeSignal _signal = new();
    private readonly RecordingScheduler _scheduler;
    private readonly RecordingHealthChecks _healthChecks;
    private readonly RecordingReconciler _reconciler = new();
    private readonly RecordingLogger _logger = new();
    private readonly RecordingNotifications _notifications = new();
    private MonitorLeaderService? _service;

    public MonitorChecksSwitchTests()
    {
        var timeline = new LoopTimeline();
        _scheduler = new RecordingScheduler("a:scheduler", timeline);
        _healthChecks = new RecordingHealthChecks("a:health", timeline);
    }

    public void Dispose() => _service?.Dispose();

    private async Task<MonitorLeaderService> StartAsync(bool? standalone, TimeSpan period)
    {
        _service = new MonitorLeaderService(_lease, _signal, _scheduler, _healthChecks, _reconciler, _logger,
            checksRunInStandaloneMonitor: standalone, recipientsPeriod: period,
            notifications: _notifications, notificationsPeriod: TimeSpan.FromMilliseconds(20));
        await _service.StartAsync(CancellationToken.None).ConfigureAwait(false);
        return _service;
    }

    private void NoCheckRan()
    {
        (_scheduler.Starts + _healthChecks.Starts).Should().Be(0, "the standalone service runs the checks");
        _scheduler.Reloads.Should().BeEmpty();
        _healthChecks.Reloads.Should().BeEmpty();
    }

    [Fact]
    public void The_container_builds_the_service_with_the_shipped_mode_and_the_ten_minute_period()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ILeaderLease>(_lease);
        services.AddSingleton<IClusterSignal>(_signal);
        services.AddSingleton<IMonitorSchedulerService>(_scheduler);
        services.AddSingleton<HealthCheckService>(_healthChecks);
        services.AddSingleton<IAlertRecipientReconciler>(_reconciler);
        services.AddHostedService<MonitorLeaderService>();
        using var provider = services.BuildServiceProvider();

        var service = provider.GetServices<IHostedService>().OfType<MonitorLeaderService>().Single();

        service.RecipientsOnly.Should().Be(MonitorChecksSwitch.ChecksRunInStandaloneMonitor);
        service.RecipientsPeriod.Should().Be(TimeSpan.FromMinutes(10));
    }

    [Fact]
    public async Task Standalone_updates_the_recipients_at_the_start_and_on_signal_under_its_own_lease()
    {
        var service = await StartAsync(standalone: true, _never);

        (await Poll.UntilAsync(() => _reconciler.Calls.Count == 1, _wait)).Should().BeTrue("a term starts with an update");
        _lease.Names.Should().Equal("monitor:recipients");
        _logger.Lines.Should().ContainSingle(l => l.Level == LogLevel.Information)
            .Which.Text.Should().Contain("standalone monitor service");

        await _signal.PublishAsync(MonitorLeaderService.ConfigChangedChannel, "m1");

        (await Poll.UntilAsync(() => _reconciler.Calls.Count == 2, _wait)).Should().BeTrue("a config change updates at once");
        await service.StopAsync(CancellationToken.None);
        NoCheckRan();
    }

    [Fact]
    public async Task Standalone_updates_the_recipients_periodically()
    {
        var service = await StartAsync(standalone: true, TimeSpan.FromMilliseconds(50));

        (await Poll.UntilAsync(() => _reconciler.Calls.Count >= 4, _wait)).Should().BeTrue();
        _lease.Terms.Should().Be(1, "the loop lasts the whole term");
        await service.StopAsync(CancellationToken.None);
        NoCheckRan();
    }

    [Fact]
    public async Task Standalone_survives_a_failing_update_and_logs_only_its_type()
    {
        _reconciler.Behaviour = () => throw new InvalidOperationException("someone@example.com");
        var service = await StartAsync(standalone: true, TimeSpan.FromMilliseconds(50));

        (await Poll.UntilAsync(() => _reconciler.Calls.Count >= 3, _wait)).Should().BeTrue("a failure does not end the loop");
        _lease.Terms.Should().Be(1);
        await service.StopAsync(CancellationToken.None);

        var errors = _logger.Lines.Where(l => l.Level == LogLevel.Error).ToList();
        errors.Should().NotBeEmpty();
        errors.Should().OnlyContain(l => l.Exception == null && l.Text.Contains(nameof(InvalidOperationException)) && !l.Text.Contains("someone@"));
    }

    [Fact]
    public async Task Standalone_never_runs_two_updates_at_once_and_covers_waiting_signals_with_one()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _reconciler.Behaviour = () => gate.Task;
        var service = await StartAsync(standalone: true, _never);
        (await Poll.UntilAsync(() => _reconciler.Calls.Count == 1, _wait)).Should().BeTrue();

        for (var i = 0; i < 5; i++)
            await _signal.PublishAsync(MonitorLeaderService.ConfigChangedChannel, "m" + i);
        await Task.Delay(200);
        _reconciler.Calls.Should().HaveCount(1, "the first update is still running");

        gate.SetResult();
        (await Poll.UntilAsync(() => _reconciler.Calls.Count == 2, _wait)).Should().BeTrue();
        await Task.Delay(200);
        _reconciler.Calls.Should().HaveCount(2, "one update covers all the signals that waited");
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Standalone_stops_cleanly()
    {
        var service = await StartAsync(standalone: true, _never);
        (await Poll.UntilAsync(() => _reconciler.Calls.Count == 1, _wait)).Should().BeTrue();

        await service.StopAsync(CancellationToken.None).WaitAsync(_wait);

        service.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue();
        _signal.Handlers.Should().BeEmpty("the subscription ends with the term");
        _logger.Lines.Should().NotContain(l => l.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task Checks_here_run_both_loops_and_reload_on_signal_as_before()
    {
        var service = await StartAsync(standalone: false, TimeSpan.FromMilliseconds(50));

        (await Poll.UntilAsync(() => _scheduler.Running && _healthChecks.Running, _wait)).Should().BeTrue();
        _lease.Names.Should().Equal("monitor:scheduler");
        await Task.Delay(300);
        _reconciler.Calls.Should().BeEmpty("the scheduler's own poll updates the recipients");

        await _signal.PublishAsync(MonitorLeaderService.ConfigChangedChannel, "m1");

        _reconciler.Calls.Should().HaveCount(1);
        _scheduler.Reloads.Should().HaveCount(1);
        _healthChecks.Reloads.Should().HaveCount(1);
        await service.StopAsync(CancellationToken.None);
        _scheduler.Running.Should().BeFalse();
        _healthChecks.Running.Should().BeFalse();
        _notifications.Calls.Should().Be(0, "the checks here notify themselves");
    }

    [Fact]
    public async Task Standalone_looks_for_notifications_again_and_again_also_after_a_failure()
    {
        _notifications.Fails = true;
        var service = await StartAsync(standalone: true, _never);

        (await Poll.UntilAsync(() => _notifications.Calls >= 3, _wait)).Should().BeTrue();
        _lease.Terms.Should().Be(1);
        _reconciler.Calls.Should().HaveCount(1, "the two loops don't disturb each other");
        await service.StopAsync(CancellationToken.None).WaitAsync(_wait);

        service.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue();
        _logger.Lines.Where(l => l.Level == LogLevel.Error).Should().NotBeEmpty()
            .And.OnlyContain(l => l.Exception == null && l.Text.Contains(nameof(InvalidOperationException)) && !l.Text.Contains("someone@"));
        NoCheckRan();
    }

    private sealed class RecordingNotifications : IIncidentNotificationSender
    {
        private int _calls;

        public bool Fails { get; set; }

        public int Calls => Volatile.Read(ref _calls);

        public Task SendWaitingAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            return Fails ? throw new InvalidOperationException("someone@example.com") : Task.CompletedTask;
        }
    }

    /// <summary>Always leader, for one term per call; like the real lease it hides the work's own cancellation.</summary>
    private sealed class FakeLease : ILeaderLease
    {
        public ConcurrentQueue<string> Names { get; } = new();

        public int Terms => Names.Count;

        public async Task RunWhileLeaderAsync(string name, Func<CancellationToken, Task> work, CancellationToken ct)
        {
            Names.Enqueue(name);
            try
            {
                await work(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
        }
    }

    private sealed class FakeSignal : IClusterSignal
    {
        public ConcurrentDictionary<object, (string Channel, Func<string, Task> Handler)> Handlers { get; } = new();

        public async Task PublishAsync(string channel, string payload)
        {
            foreach (var (_, handler) in Handlers.Values.Where(h => h.Channel == channel))
                await handler(payload).ConfigureAwait(false);
        }

        public IDisposable Subscribe(string channel, Func<string, Task> handler)
        {
            var subscription = new Subscription(this);
            Handlers[subscription] = (channel, handler);
            return subscription;
        }

        private sealed class Subscription(FakeSignal owner) : IDisposable
        {
            public void Dispose() => owner.Handlers.TryRemove(this, out _);
        }
    }

    private sealed class RecordingLogger : ILogger<MonitorLeaderService>
    {
        public ConcurrentQueue<(LogLevel Level, string Text, Exception? Exception)> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Enqueue((logLevel, formatter(state, exception), exception));
    }
}
