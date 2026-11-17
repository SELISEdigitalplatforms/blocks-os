using Blocks.Genesis;
using Microsoft.Extensions.Options;
using Scheduler.DomainService.Events;
using Scheduler.DomainService.Services;

namespace Scheduler.DomainService.Consumers
{
    public class ScheduleJobUpsertedConsumer : IConsumer<ScheduleJobUpsertedEvent>
    {
        private readonly IScheduleJobRegistry _scheduleJobRegistry;
        private readonly ScheduleApplyOptions _options;
        private readonly TimeProvider _timeProvider;

        public ScheduleJobUpsertedConsumer(
            IScheduleJobRegistry scheduleJobRegistry, IOptions<ScheduleApplyOptions>? options = null, TimeProvider? timeProvider = null)
        {
            _scheduleJobRegistry = scheduleJobRegistry;
            _options = options?.Value ?? new ScheduleApplyOptions();
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        public async Task Consume(ScheduleJobUpsertedEvent @event)
        {
            ArgumentNullException.ThrowIfNull(@event);
            // Re-reads the schedule under its lock; retried for a while, then left to the periodic reconcile.
            await ConsumerApplyRetry.ApplyAsync(_scheduleJobRegistry, @event.TenantId, @event.ItemId, _options, _timeProvider)
                .ConfigureAwait(false);
        }
    }
}
