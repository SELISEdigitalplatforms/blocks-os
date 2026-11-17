using Blocks.Genesis;
using Scheduler.DomainService.Events;
using Scheduler.DomainService.Services;

namespace Scheduler.DomainService.Consumers
{
    public class ScheduleJobUpsertedConsumer : IConsumer<ScheduleJobUpsertedEvent>
    {
        private readonly IScheduleJobRegistry _scheduleJobRegistry;

        public ScheduleJobUpsertedConsumer(IScheduleJobRegistry scheduleJobRegistry)
        {
            _scheduleJobRegistry = scheduleJobRegistry;
        }

        public async Task Consume(ScheduleJobUpsertedEvent @event)
        {
            ArgumentNullException.ThrowIfNull(@event);
            // Re-reads the schedule under its lock; a failure goes back to the queue for a retry.
            await _scheduleJobRegistry.ApplyScheduleAsync(@event.TenantId, @event.ItemId, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
