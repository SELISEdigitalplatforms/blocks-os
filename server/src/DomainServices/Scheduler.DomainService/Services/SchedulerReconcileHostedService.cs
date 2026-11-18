using Blocks.Distributed;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Scheduler.DomainService.Services
{
    /// <summary>
    /// Every <see cref="SchedulerReconcileOptions.Interval"/> (5 min), one replica (the holder of the Redis lease
    /// <see cref="LeaseName"/>) runs the full reseed. Genesis acks a registry message even when its consumer failed,
    /// so an upsert or delete that could not be applied is otherwise lost; the reconcile brings the jobs back in line.
    /// Every apply is idempotent and takes the schedule's lock, so a reconcile racing a consumer is safe.
    /// </summary>
    public sealed partial class SchedulerReconcileHostedService(
        IScheduleJobRegistry scheduleJobRegistry,
        ILeaderLease lease,
        IOptions<SchedulerReconcileOptions> options,
        TimeProvider timeProvider,
        ILogger<SchedulerReconcileHostedService> logger) : BackgroundService
    {
        public const string LeaseName = "scheduler:reconcile";

        private static readonly TimeSpan _retryAfterLeaseFailure = TimeSpan.FromSeconds(10);

        private readonly TimeSpan _interval = options.Value.Interval;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    // Waits for the lease, runs the loop while holding it, and waits again after a loss.
                    await lease.RunWhileLeaderAsync(LeaseName, ReconcileWhileLeaderAsync, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
#pragma warning disable CA1031 // The loop never ends the host; it logs and tries again.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    LogLeaseFailed(logger, ex);
                }

                try
                {
                    await Task.Delay(_retryAfterLeaseFailure, timeProvider, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
            }
        }

        private async Task ReconcileWhileLeaderAsync(CancellationToken leaderToken)
        {
            while (true)
            {
                // Throws OperationCanceledException when the lease is lost or the host stops; the lease handles it.
                await Task.Delay(_interval, timeProvider, leaderToken).ConfigureAwait(false);
                try
                {
                    await scheduleJobRegistry.RegisterAllAsync(leaderToken).ConfigureAwait(false);
                    LogReconciled(logger);
                }
                catch (OperationCanceledException) when (leaderToken.IsCancellationRequested)
                {
                    throw;
                }
#pragma warning disable CA1031 // A failed pass is retried at the next interval.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    LogReconcileFailed(logger, ex, _interval.TotalSeconds);
                }
            }
        }

        [LoggerMessage(Level = LogLevel.Information, Message = "Scheduler reconcile completed.")]
        private static partial void LogReconciled(ILogger logger);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Scheduler reconcile failed; next try in {IntervalSeconds} s.")]
        private static partial void LogReconcileFailed(ILogger logger, Exception exception, double intervalSeconds);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Scheduler reconcile lease loop failed; retrying.")]
        private static partial void LogLeaseFailed(ILogger logger, Exception exception);
    }
}
