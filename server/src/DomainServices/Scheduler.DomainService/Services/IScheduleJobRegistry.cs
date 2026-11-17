namespace Scheduler.DomainService.Services
{
    public interface IScheduleJobRegistry
    {
        /// <summary>
        /// The one entry point for upsert, delete and reseed: takes the lock <c>scheduler:schedule:{tenantId}:{scheduleId}</c>,
        /// reads the schedule from Mongo, then adds or updates its recurring job (active) or removes it (missing or
        /// inactive). Throws <see cref="ScheduleLockUnavailableException"/>, having applied nothing, when the lock
        /// cannot be taken (Redis down, or held for too long) or is lost before the write.
        /// </summary>
        Task ApplyScheduleAsync(string tenantId, string scheduleId, CancellationToken cancellationToken);

        /// <summary>The reseed: <see cref="ApplyScheduleAsync"/> for every stored schedule and every existing job.</summary>
        Task RegisterAllAsync(CancellationToken cancellationToken);
    }
}
