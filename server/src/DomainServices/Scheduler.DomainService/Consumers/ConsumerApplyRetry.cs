using Scheduler.DomainService.Services;

namespace Scheduler.DomainService.Consumers
{
    /// <summary>
    /// A registry consumer retries a failed apply (lock not taken, Redis or Mongo briefly down) with backoff for
    /// <see cref="ScheduleApplyOptions.ConsumerRetryBudget"/>, then rethrows. Genesis acks the message either way, so
    /// what is still missing after that is applied by <see cref="SchedulerReconcileHostedService"/>.
    /// </summary>
    internal static class ConsumerApplyRetry
    {
        private static readonly TimeSpan _firstDelay = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan _maxDelay = TimeSpan.FromSeconds(15);

        public static async Task ApplyAsync(
            IScheduleJobRegistry registry, string tenantId, string scheduleId, ScheduleApplyOptions options, TimeProvider timeProvider)
        {
            var started = timeProvider.GetTimestamp();
            var delay = _firstDelay;
            while (true)
            {
                try
                {
                    await registry.ApplyScheduleAsync(tenantId, scheduleId, CancellationToken.None).ConfigureAwait(false);
                    return;
                }
                // No retry can bring missing zone data; everything else may pass.
                catch (Exception ex) when (ex is not TimeZoneDataMissingException
                                           && timeProvider.GetElapsedTime(started) + delay < options.ConsumerRetryBudget)
                {
                }

                await Task.Delay(delay, timeProvider).ConfigureAwait(false);
                delay = delay * 2 < _maxDelay ? delay * 2 : _maxDelay;
            }
        }
    }
}
