namespace Scheduler.DomainService.Services
{
    /// <summary>The per-schedule lock that every apply takes (<see cref="ScheduleJobRegistry.ApplyScheduleAsync"/>).</summary>
    public sealed class ScheduleApplyOptions
    {
        /// <summary>Lifetime of the lock in Redis. An apply is one Mongo read and one Hangfire write, well inside it.</summary>
        public TimeSpan LockTtl { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>
        /// How long an apply keeps trying to take the lock (held by another replica, or Redis not answering) before it
        /// gives up with <see cref="ScheduleLockUnavailableException"/>, so the message or the reseed is retried.
        /// </summary>
        public TimeSpan LockWait { get; set; } = TimeSpan.FromSeconds(30);
    }

    public sealed class TimeZoneDataMissingException : Exception
    {
        public TimeZoneDataMissingException()
        {
        }

        public TimeZoneDataMissingException(string message)
            : base(message)
        {
        }

        public TimeZoneDataMissingException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }

    /// <summary>
    /// An apply could not take the schedule's lock, or lost it before writing; nothing was applied. Thrown so the queue
    /// redelivers the message, or the reseed retries: a schedule is never applied without its lock.
    /// </summary>
    public sealed class ScheduleLockUnavailableException : Exception
    {
        public ScheduleLockUnavailableException()
        {
        }

        public ScheduleLockUnavailableException(string message)
            : base(message)
        {
        }

        public ScheduleLockUnavailableException(string message, Exception innerException)
            : base(message, innerException)
        {
        }

        public ScheduleLockUnavailableException(string tenantId, string scheduleId, bool lost)
            : base(lost
                ? $"Schedule {scheduleId} (tenant {tenantId}) not applied: its lock was lost before the write; retry later."
                : $"Schedule {scheduleId} (tenant {tenantId}) not applied: its lock could not be taken; retry later.")
        {
            TenantId = tenantId;
            ScheduleId = scheduleId;
        }

        public string? TenantId { get; }

        public string? ScheduleId { get; }
    }
}
