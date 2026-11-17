using Blocks.Genesis;
using Microsoft.Extensions.Options;
using Scheduler.DomainService.Events;
using Scheduler.DomainService.Services;

namespace Scheduler.DomainService.Consumers
{
    public class ScheduleJobDeletedConsumer : IConsumer<ScheduleJobDeletedEvent>
    {
        private readonly IScheduleJobRegistry _scheduleJobRegistry;
        private readonly ScheduleApplyOptions _options;
        private readonly TimeProvider _timeProvider;

        public ScheduleJobDeletedConsumer(
            IScheduleJobRegistry scheduleJobRegistry, IOptions<ScheduleApplyOptions>? options = null, TimeProvider? timeProvider = null)
        {
            _scheduleJobRegistry = scheduleJobRegistry;
            _options = options?.Value ?? new ScheduleApplyOptions();
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        public async Task Consume(ScheduleJobDeletedEvent @event)
        {
            ArgumentNullException.ThrowIfNull(@event);
            // Same entry point as an upsert: the job is removed only if the schedule is still gone or inactive.
            await ConsumerApplyRetry.ApplyAsync(_scheduleJobRegistry, @event.TenantId, @event.ItemId, _options, _timeProvider)
                .ConfigureAwait(false);
        }
    }
}
