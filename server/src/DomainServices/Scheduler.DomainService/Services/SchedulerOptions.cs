namespace Scheduler.DomainService.Services
{
    /// <summary>Scheduler.Worker's Hangfire settings, section <c>Scheduler</c>.</summary>
    public sealed class SchedulerOptions
    {
        public const string SectionName = "Scheduler";

        /// <summary>A first run that starts later than this after its occurrence is skipped (<see cref="OccurrenceGuardFilter"/>).</summary>
        /// <remarks>
        /// Five minutes: a burst at the top of the hour (every schedule on <c>0 * * * *</c>) queues behind the workers, and
        /// a webhook call can take 30 s, so a legitimate fire can start minutes after its occurrence.
        /// </remarks>
        public TimeSpan MaxStartDelay { get; set; } = TimeSpan.FromMinutes(5);

        /// <summary>Hangfire workers per replica.</summary>
        public int WorkerCount { get; set; } = 10;
    }
}
