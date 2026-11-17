using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Scheduler.DomainService.Services
{
    /// <summary>
    /// Brings the shared Hangfire recurring jobs in line with Mongo at startup (adds the active schedules, removes jobs
    /// whose schedule is gone or inactive). A failed reseed (Mongo or Redis down, a lock not taken) is retried until
    /// it works, with 2, 4, 8, 16, 32 and then 60 s between attempts. It never stops the host: the jobs already in the
    /// shared storage keep firing meanwhile, and every apply is idempotent.
    /// </summary>
    public sealed partial class SchedulerReseedHostedService : BackgroundService
    {
        private static readonly TimeSpan _maxDelay = TimeSpan.FromSeconds(60);

        private readonly IScheduleJobRegistry _scheduleJobRegistry;
        private readonly TimeProvider _timeProvider;
        private readonly ILogger<SchedulerReseedHostedService> _logger;

        public SchedulerReseedHostedService(
            IScheduleJobRegistry scheduleJobRegistry,
            TimeProvider timeProvider,
            ILogger<SchedulerReseedHostedService> logger)
        {
            _scheduleJobRegistry = scheduleJobRegistry;
            _timeProvider = timeProvider;
            _logger = logger;
        }

        /// <summary>The wait after failed attempt <paramref name="attempt"/>: 2, 4, 8, 16, 32, then 60 seconds.</summary>
        public static TimeSpan DelayAfterAttempt(int attempt) =>
            attempt >= 6 ? _maxDelay : TimeSpan.FromSeconds(Math.Min(1 << attempt, _maxDelay.TotalSeconds));

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            LogStarting(_logger);

            // After a partial failure only the schedules that failed are applied again.
            IReadOnlyCollection<ScheduleRef>? retryOnly = null;
            for (var attempt = 1; !stoppingToken.IsCancellationRequested; attempt++)
            {
                try
                {
                    if (retryOnly is null)
                    {
                        await _scheduleJobRegistry.RegisterAllAsync(stoppingToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await _scheduleJobRegistry.ApplyManyAsync(retryOnly, stoppingToken).ConfigureAwait(false);
                    }

                    LogCompleted(_logger, attempt);
                    return;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (ScheduleApplyIncompleteException ex) when (ex.Failed.Count > 0)
                {
                    retryOnly = ex.Failed;
                    LogAttemptFailed(_logger, ex, attempt, DelayAfterAttempt(attempt).TotalSeconds);
                }
#pragma warning disable CA1031 // Any failure (Mongo, Redis, a lock not taken) means: wait and retry.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    LogAttemptFailed(_logger, ex, attempt, DelayAfterAttempt(attempt).TotalSeconds);
                }

                try
                {
                    await Task.Delay(DelayAfterAttempt(attempt), _timeProvider, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
            }
        }

        [LoggerMessage(Level = LogLevel.Information, Message = "Scheduler reseed: bringing the shared Hangfire recurring jobs in line with Mongo.")]
        private static partial void LogStarting(ILogger logger);

        [LoggerMessage(Level = LogLevel.Information, Message = "Scheduler reseed completed on attempt {Attempt}.")]
        private static partial void LogCompleted(ILogger logger, int attempt);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Scheduler reseed attempt {Attempt} failed; retrying in {DelaySeconds} s.")]
        private static partial void LogAttemptFailed(ILogger logger, Exception exception, int attempt, double delaySeconds);
    }
}
