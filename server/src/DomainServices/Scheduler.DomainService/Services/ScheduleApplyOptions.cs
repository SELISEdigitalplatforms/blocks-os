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

        /// <summary>
        /// How long a registry consumer keeps retrying a failed apply (with backoff) before it gives up. Genesis acks
        /// the message either way; the periodic reconcile applies what was missed.
        /// </summary>
        public TimeSpan ConsumerRetryBudget { get; set; } = TimeSpan.FromMinutes(1);
    }

    /// <summary>The leader-only periodic reconcile (<see cref="SchedulerReconcileHostedService"/>).</summary>
    public sealed class SchedulerReconcileOptions
    {
        public const string SectionName = "Scheduler:Reconcile";

        /// <summary>Time between two reconciles of every schedule.</summary>
        public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(5);
    }

    /// <summary>Some schedules of a reseed or reconcile were not applied; <see cref="Failed"/> lists them.</summary>
    public sealed class ScheduleApplyIncompleteException : AggregateException
    {
        public ScheduleApplyIncompleteException()
        {
        }

        public ScheduleApplyIncompleteException(string message)
            : base(message)
        {
        }

        public ScheduleApplyIncompleteException(string message, Exception innerException)
            : base(message, innerException)
        {
        }

        public ScheduleApplyIncompleteException(IReadOnlyList<ScheduleRef> failed, IEnumerable<Exception> errors)
            : base($"{failed?.Count ?? 0} schedules were not applied.", errors)
        {
            Failed = failed ?? [];
        }

        public IReadOnlyList<ScheduleRef> Failed { get; } = [];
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
