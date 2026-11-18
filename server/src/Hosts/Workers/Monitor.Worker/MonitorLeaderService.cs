using System.Diagnostics.CodeAnalysis;
using Blocks.Distributed;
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
/// </summary>
public sealed partial class MonitorLeaderService(
    ILeaderLease lease,
    IClusterSignal signal,
    IMonitorSchedulerService scheduler,
    HealthCheckService healthChecks,
    IAlertRecipientReconciler reconciler,
    ILogger<MonitorLeaderService> logger,
    TimeSpan? retryDelay = null) : BackgroundService
{
    /// <summary>The leader lease (Redis key <c>{prefix}lock:leader:monitor:scheduler</c>).</summary>
    public const string LeaseName = "monitor:scheduler";

    /// <summary>Signal channel: a monitor or heartbeat configuration changed; the leader reloads.</summary>
    public const string ConfigChangedChannel = MonitorConstants.ConfigChangedChannel;

    /// <summary>Wait before trying again after a term ended because a loop failed or stopped on its own.</summary>
    internal TimeSpan RetryDelay { get; } = retryDelay ?? TimeSpan.FromSeconds(5);

    [SuppressMessage("Design", "CA1031", Justification = "A failed term is logged and the lease is tried again; the host keeps running.")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Returns when stopping, or (after releasing the lease) when the loops ended on their own; rethrows a
                // loop's failure after releasing the lease.
                await lease.RunWhileLeaderAsync(LeaseName, RunAsLeaderAsync, stoppingToken).ConfigureAwait(false);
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

    /// <summary>
    /// The old consumer's work, on the leader: monitors inserted elsewhere (blocks-release) get their "All monitors"
    /// people first (H18), then both loops reload. A failing step is logged and never stops the next one (C24).
    /// </summary>
    [SuppressMessage("Design", "CA1031", Justification = "Each step's failure is logged; a reload must never stop the leader.")]
    internal async Task ReloadAsync()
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Leading the monitor scheduler and health checks")]
    private static partial void LogLeading(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Monitor leader term ended with a failure; trying again")]
    private static partial void LogTermFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Alert recipient reconciliation failed: {ErrorType}")]
    private static partial void LogReconcileFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Reloading the {Loop} failed")]
    private static partial void LogReloadFailed(ILogger logger, Exception exception, string loop);
}
