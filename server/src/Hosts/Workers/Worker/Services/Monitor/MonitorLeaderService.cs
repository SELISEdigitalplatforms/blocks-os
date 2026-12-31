using System.Diagnostics.CodeAnalysis;
using Blocks.Distributed;
using Monitor.DomainService.Alert.Services;
using Monitor.DomainService.AlertRecipients.Services;
using Monitor.DomainService.Health.Services;
using Monitor.DomainService.Monitor.Services;
using Monitor.DomainService.Shared.Utilities;

namespace Monitor.Worker;

/// <summary>
/// Runs the outbound monitor scheduler (<see cref="IMonitorSchedulerService"/>) and the heartbeat checker
/// (<see cref="HealthCheckService"/>) on exactly one Monitor.Worker replica: the holder of the Redis leader lease
/// <see cref="LeaseName"/> (Blocks.Distributed <see cref="ILeaderLease"/>, design §9.2). Two schedulers would ping every
/// monitor twice and two checkers would raise every "No ping" twice.
/// <list type="bullet">
/// <item>The lease (Phase 0): the work's token is cancelled ttl/3 before the lease can expire in Redis, and nothing runs
/// while Redis cannot be reached. A replica that dies is replaced within ttl + ttl/3.</item>
/// <item>Both loops run in one term and share its token. When one ends on its own or fails, the other is stopped too,
/// the lease is given up and taken again after <see cref="RetryDelay"/>, so the two always run together.</item>
/// <item>While leader, the replica listens on <see cref="ConfigChangedChannel"/>, which any replica's
/// <c>MonitorConfigurationUpdateConsumer</c> (and the Api, for heartbeat configs) publishes to, and reloads at once
/// (<see cref="ReloadAsync"/>). A lost signal is caught by each loop's own poll.</item>
/// </list>
/// When the checks run in the standalone monitor service (<see cref="MonitorChecksSwitch"/>), neither loop runs here: the
/// holder of <see cref="RecipientsLeaseName"/> only updates the alert recipients (<see cref="RunRecipientsOnlyAsync"/>)
/// and sends the in-app notifications of the incidents that service saved (<see cref="SendNotificationsAsync"/>).
/// </summary>
public sealed partial class MonitorLeaderService(
    ILeaderLease lease,
    IClusterSignal signal,
    IMonitorSchedulerService scheduler,
    HealthCheckService healthChecks,
    IAlertRecipientReconciler reconciler,
    ILogger<MonitorLeaderService> logger,
    TimeSpan? retryDelay = null,
    bool? checksRunInStandaloneMonitor = null,
    TimeSpan? recipientsPeriod = null,
    IIncidentNotificationSender? notifications = null,
    TimeSpan? notificationsPeriod = null) : BackgroundService
{
    /// <summary>The leader lease (Redis key <c>{prefix}lock:leader:monitor:scheduler</c>).</summary>
    public const string LeaseName = "monitor:scheduler";

    /// <summary>
    /// The lease while the checks run in the standalone service, which reads <see cref="LeaseName"/>'s key as "a Blocks
    /// worker is checking".
    /// </summary>
    public const string RecipientsLeaseName = "monitor:recipients";

    /// <summary>Signal channel: a monitor or heartbeat configuration changed; the leader reloads.</summary>
    public const string ConfigChangedChannel = MonitorConstants.ConfigChangedChannel;

    /// <summary>Wait before trying again after a term ended because a loop failed or stopped on its own.</summary>
    internal TimeSpan RetryDelay { get; } = retryDelay ?? TimeSpan.FromSeconds(5);

    /// <summary>Whether the checks run elsewhere: <see cref="MonitorChecksSwitch"/>, unless a test says otherwise.</summary>
    internal bool RecipientsOnly { get; } = checksRunInStandaloneMonitor ?? MonitorChecksSwitch.ChecksRunInStandaloneMonitor;

    /// <summary>Longest wait between two recipient updates; the same as the scheduler's own poll.</summary>
    internal TimeSpan RecipientsPeriod { get; } = recipientsPeriod ?? TimeSpan.FromMinutes(10);

    /// <summary>Wait between two looks for notifications to send.</summary>
    internal TimeSpan NotificationsPeriod { get; } = notificationsPeriod ?? TimeSpan.FromSeconds(10);

    [SuppressMessage("Design", "CA1031", Justification = "A failed term is logged and the lease is tried again; the host keeps running.")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Returns when stopping, or (after releasing the lease) when the loops ended on their own; rethrows a
                // loop's failure after releasing the lease.
                await (RecipientsOnly
                    ? lease.RunWhileLeaderAsync(RecipientsLeaseName, RunWithoutChecksAsync, stoppingToken)
                    : lease.RunWhileLeaderAsync(LeaseName, RunAsLeaderAsync, stoppingToken)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogTermFailed(logger, ex);
            }

            try
            {
                await Task.Delay(RetryDelay, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One term as leader: both loops, and reloads on signal, until the term's token is cancelled.</summary>
    [SuppressMessage("Design", "CA1031", Justification = "Waiting for the stopped loops; the first loop's outcome is reported.")]
    private async Task RunAsLeaderAsync(CancellationToken term)
    {
        LogLeading(logger);
        using var reloads = signal.Subscribe(ConfigChangedChannel, _ => ReloadAsync());
        using var both = CancellationTokenSource.CreateLinkedTokenSource(term);

        Task[] loops = [Task.Run(() => scheduler.StartAsync(both.Token), CancellationToken.None),
            Task.Run(() => healthChecks.StartAsync(both.Token), CancellationToken.None)];

        var first = await Task.WhenAny(loops).ConfigureAwait(false);
        await both.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(loops).ConfigureAwait(false);
        }
        catch (Exception) when (loops.All(l => l.IsCompleted))
        {
            // The loops stop by cancellation; a failure is reported below from the loop that ended first.
        }

        if (term.IsCancellationRequested)
        {
            // Lease lost or host stopping: the lease reports which.
            term.ThrowIfCancellationRequested();
        }

        // A loop ended while the term was still on: give the lease up and start both again.
        if (first.IsFaulted)
        {
            throw new InvalidOperationException("A monitor loop failed; both are restarted.", first.Exception!.GetBaseException());
        }

        throw new InvalidOperationException("A monitor loop stopped on its own; both are restarted.");
    }

    /// <summary>One term as leader while the checks run elsewhere. Both loops end only with the term.</summary>
    private Task RunWithoutChecksAsync(CancellationToken term)
    {
        LogRecipientsOnly(logger);
        return Task.WhenAll(RunRecipientsOnlyAsync(term), SendNotificationsAsync(term));
    }

    [SuppressMessage("Design", "CA1031", Justification = "The failure is logged; the next look tries again.")]
    private async Task SendNotificationsAsync(CancellationToken term)
    {
        if (notifications is null)
        {
            return;
        }

        while (true)
        {
            try
            {
                await notifications.SendWaitingAsync(term).ConfigureAwait(false);
            }
            catch (Exception ex) when (!term.IsCancellationRequested)
            {
                LogNotificationsFailed(logger, ex.GetType().Name);
            }

            await Task.Delay(NotificationsPeriod, term).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Updates the alert recipients at once, on signal and at least
    /// every <see cref="RecipientsPeriod"/>, until the term's token is cancelled. One loop does all three, so two updates
    /// never run at once.
    /// </summary>
    [SuppressMessage("Reliability", "CA2000", Justification = "A signal being delivered while the term ends may still release the semaphore; it holds no handle.")]
    private async Task RunRecipientsOnlyAsync(CancellationToken term)
    {
        var changed = new SemaphoreSlim(0);
        using var changes = signal.Subscribe(ConfigChangedChannel, _ =>
        {
            changed.Release();
            return Task.CompletedTask;
        });

        while (true)
        {
            await ReconcileRecipientsAsync().ConfigureAwait(false);
            await changed.WaitAsync(RecipientsPeriod, term).ConfigureAwait(false);
            while (changed.CurrentCount > 0)
            {
                // Signals that came meanwhile: the next update covers them all.
                await changed.WaitAsync(term).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The old consumer's work, on the leader: monitors inserted elsewhere (blocks-release) get their "All monitors"
    /// people first (H18), then both loops reload. A failing step is logged and never stops the next one (C24).
    /// </summary>
    [SuppressMessage("Design", "CA1031", Justification = "Each step's failure is logged; a reload must never stop the leader.")]
    internal async Task ReloadAsync()
    {
        await ReconcileRecipientsAsync().ConfigureAwait(false);

        try
        {
            await scheduler.LoadMonitorsFromDatabaseAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogReloadFailed(logger, ex, "scheduler");
        }

        try
        {
            await healthChecks.LoadMonitorsFromDatabaseAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogReloadFailed(logger, ex, "health checks");
        }
    }

    [SuppressMessage("Design", "CA1031", Justification = "The failure is logged; it must never stop the leader.")]
    private async Task ReconcileRecipientsAsync()
    {
        try
        {
            await reconciler.ReconcileAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Only the type name leaves the catch: the exception itself is never logged (C20).
            LogReconcileFailed(logger, ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Leading the monitor scheduler and health checks")]
    private static partial void LogLeading(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Monitor checks run in the standalone monitor service; leading only the alert recipient updates and the in-app notifications")]
    private static partial void LogRecipientsOnly(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Monitor leader term ended with a failure; trying again")]
    private static partial void LogTermFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Alert recipient reconciliation failed: {ErrorType}")]
    private static partial void LogReconcileFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Looking for in-app notifications to send failed: {ErrorType}")]
    private static partial void LogNotificationsFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Reloading the {Loop} failed")]
    private static partial void LogReloadFailed(ILogger logger, Exception exception, string loop);
}
