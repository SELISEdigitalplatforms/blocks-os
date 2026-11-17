using Blocks.Genesis;
using Scheduler.DomainService.Events;
using Scheduler.DomainService.Services;

namespace Scheduler.DomainService.Consumers
{
    public class ScheduleJobDeletedConsumer : IConsumer<ScheduleJobDeletedEvent>
    {
        private readonly IScheduleJobRegistry _scheduleJobRegistry;

        public ScheduleJobDeletedConsumer(IScheduleJobRegistry scheduleJobRegistry)
        {
            _scheduleJobRegistry = scheduleJobRegistry;
        }

        public async Task Consume(ScheduleJobDeletedEvent @event)
        {
            ArgumentNullException.ThrowIfNull(@event);
            // Same entry point as an upsert: the job is removed only if the schedule is still gone or inactive.
            await _scheduleJobRegistry.ApplyScheduleAsync(@event.TenantId, @event.ItemId, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
