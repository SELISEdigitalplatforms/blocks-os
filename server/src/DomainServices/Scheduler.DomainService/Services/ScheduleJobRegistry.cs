using Blocks.Distributed;
using Blocks.Genesis.Entities.Logic;
using DataAccess.InternalService.Notifications;
using Hangfire;
using Hangfire.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scheduler.DomainService.Repositories;
using Scheduler.DomainService.Utils;

namespace Scheduler.DomainService.Services
{
    /// <summary>
    /// Keeps the shared Hangfire recurring jobs equal to the stored schedules (design §9.2). Upsert, delete and reseed
    /// all go through <see cref="ApplyScheduleAsync"/>: it takes the schedule's Redis lock, re-reads the schedule and
    /// adds or removes its job, so any replica may apply any message in any order and the jobs end up as stored.
    /// </summary>
    public sealed partial class ScheduleJobRegistry : IScheduleJobRegistry
    {
        /// <summary>Schedules applied at once by a reseed (different schedules, so different locks).</summary>
        private const int _reseedParallelism = 4;

        /// <summary>Applies of one schedule in a row whose lock ran out during the write before giving up.</summary>
        private const int _maxWriteAttempts = 3;

        private static readonly TimeSpan _firstRetryDelay = TimeSpan.FromMilliseconds(100);
        private static readonly TimeSpan _maxRetryDelay = TimeSpan.FromSeconds(2);

        private readonly IScheduleRepository _scheduleRepository;
        private readonly IRecurringJobManager _recurringJobs;
        private readonly JobStorage _jobStorage;
        private readonly IDistributedLock _locks;
        private readonly ILogger<ScheduleJobRegistry> _logger;
        private readonly ScheduleApplyOptions _options;
        private readonly TimeProvider _timeProvider;
        private readonly IBuiltInNotificationSender? _builtIn;
        private readonly bool _zoneDataAvailable;

        public ScheduleJobRegistry(
            IScheduleRepository scheduleRepository,
            IRecurringJobManager recurringJobs,
            JobStorage jobStorage,
            IDistributedLock locks,
            ILogger<ScheduleJobRegistry> logger,
            IOptions<ScheduleApplyOptions>? options = null,
            TimeProvider? timeProvider = null,
            IBuiltInNotificationSender? builtInNotifications = null,
            Func<bool>? zoneDataAvailable = null)
        {
            _scheduleRepository = scheduleRepository;
            _recurringJobs = recurringJobs;
            _jobStorage = jobStorage;
            _locks = locks;
            _logger = logger;
            _options = options?.Value ?? new ScheduleApplyOptions();
            _timeProvider = timeProvider ?? TimeProvider.System;
            _builtIn = builtInNotifications;
            // Probed once, at startup. Without zone data every non-UTC schedule would look like an unknown zone.
            _zoneDataAvailable = (zoneDataAvailable ?? ScheduleTimeZones.ZoneDataAvailable)();
            if (!_zoneDataAvailable)
            {
                LogZoneDataMissing(_logger);
            }
        }

        /// <summary>The Redis lock of one schedule (under the <c>Blocks.Distributed</c> key prefix).</summary>
        public static string LockKey(string tenantId, string scheduleId) => $"scheduler:schedule:{tenantId}:{scheduleId}";

        /// <summary>The recurring job id, unchanged from the old scheduler.</summary>
        public static string RecurringJobId(string scheduleId, string tenantId) => $"{scheduleId}-{tenantId}";

        public async Task ApplyScheduleAsync(string tenantId, string scheduleId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(tenantId);
            ArgumentException.ThrowIfNullOrWhiteSpace(scheduleId);
            EnsureZoneData();
            var jobId = RecurringJobId(scheduleId, tenantId);

            for (var attempt = 1; ; attempt++)
            {
                var handle = await AcquireAsync(tenantId, scheduleId, cancellationToken).ConfigureAwait(false);
                bool heldThroughWrite;
                try
                {
                    heldThroughWrite = await ApplyLockedAsync(handle, tenantId, scheduleId, jobId).ConfigureAwait(false);
                }
                finally
                {
                    await handle.DisposeAsync().ConfigureAwait(false);
                }

                if (heldThroughWrite)
                {
                    return;
                }

                // The lock ran out during the write: it may have landed after another replica's apply. Apply again,
                // so the job ends as stored.
                LogLockLostDuringWrite(_logger, scheduleId, tenantId, attempt);
                if (attempt >= _maxWriteAttempts)
                {
                    throw new ScheduleLockUnavailableException(tenantId, scheduleId, lost: true);
                }
            }
        }

        /// <summary>
        /// The read and the write, under the schedule's lock. Returns false when the lock was lost during the write
        /// (checked with an owner-checked extend after it).
        /// </summary>
        private async Task<bool> ApplyLockedAsync(ILockHandle handle, string tenantId, string scheduleId, string jobId)
        {
            // System scope: Genesis hands a consumer the sender's context, and a user's data-access policy must never
            // hide the schedule (an apply would then remove its job).
            var (tenantActive, schedule) = await SystemScope.RunAsync(async () =>
            {
                // The old reseed loaded enabled tenants only: a disabled or removed tenant has no jobs.
                if (!await _scheduleRepository.IsTenantActiveAsync(tenantId).ConfigureAwait(false))
                {
                    return (false, (Schedule?)null);
                }

                return (true, await _scheduleRepository.GetByIdAsync(scheduleId, tenantId).ConfigureAwait(false));
            }).ConfigureAwait(false);

            if (!tenantActive)
            {
                LogRemoved(_logger, scheduleId, tenantId, "of a disabled or removed tenant");
                return await RemoveAsync(handle, tenantId, scheduleId, jobId).ConfigureAwait(false);
            }

            if (schedule is null || !schedule.IsActive)
            {
                LogRemoved(_logger, scheduleId, tenantId, schedule is null ? "gone" : "inactive");
                return await RemoveAsync(handle, tenantId, scheduleId, jobId).ConfigureAwait(false);
            }

            // Workflow (internal) schedules tell their owner; others the tenant's configured audience.
            var owner = schedule.Kind == ScheduleKind.Internal ? schedule.CreatedBy : null;

            if (!ScheduleTimeZones.TryResolve(schedule.TimeZone, out var timeZone))
            {
                // Fail loud, never silently UTC: the job is dropped and the owner told. No rethrow, since a retry
                // cannot bring missing zone data.
                LogUnknownZone(_logger, scheduleId, tenantId, schedule.TimeZone);
                var held = await RemoveAsync(handle, tenantId, scheduleId, jobId).ConfigureAwait(false);
                await ScheduleRegistrationNotifier.NotifyAsync(_builtIn, tenantId, null, scheduleId, workflowId: null).ConfigureAwait(false);
                return held;
            }

            if (!ScheduleTimeZones.IsValidCron(schedule.CronExpression))
            {
                // Same as an unknown zone: a retry cannot fix the stored cron, so drop the job and tell the owner.
                LogInvalidCron(_logger, scheduleId, tenantId, schedule.CronExpression);
                var held = await RemoveAsync(handle, tenantId, scheduleId, jobId).ConfigureAwait(false);
                await ScheduleRegistrationNotifier.NotifyAsync(_builtIn, tenantId, owner, scheduleId, workflowId: null).ConfigureAwait(false);
                return held;
            }

            var options = new RecurringJobOptions
            {
                TimeZone = timeZone,
                // After downtime a missed occurrence is skipped, not fired late (design §9.2).
                MisfireHandling = MisfireHandlingMode.Ignorable,
            };

            await EnsureStillHeldAsync(handle, tenantId, scheduleId).ConfigureAwait(false);
            try
            {
                _recurringJobs.AddOrUpdate<SchedulePublisherService>(
                    jobId, publisher => publisher.Publish(scheduleId, tenantId), schedule.CronExpression, options);
            }
            catch (Exception)
            {
                // Told once per schedule (throttled), then the original failure goes on to the retry.
                await ScheduleRegistrationNotifier.NotifyAsync(_builtIn, tenantId, owner, scheduleId, workflowId: null).ConfigureAwait(false);
                throw;
            }

            return await handle.ExtendAsync(_options.LockTtl).ConfigureAwait(false);
        }

        private async Task<bool> RemoveAsync(ILockHandle handle, string tenantId, string scheduleId, string jobId)
        {
            await EnsureStillHeldAsync(handle, tenantId, scheduleId).ConfigureAwait(false);
            _recurringJobs.RemoveIfExists(jobId);
            return await handle.ExtendAsync(_options.LockTtl).ConfigureAwait(false);
        }

        /// <summary>
        /// The reseed: applies every stored active schedule and every schedule that has a job in the shared storage,
        /// so jobs whose schedule is gone or inactive are removed. Throws if any schedule could not be applied; the
        /// caller retries (every apply is idempotent).
        /// </summary>
        public async Task RegisterAllAsync(CancellationToken cancellationToken)
        {
            EnsureZoneData();
            var targets = new HashSet<ScheduleRef>();
            foreach (var tenant in await _scheduleRepository.GetSchedulesFromAllTenantsAsync().ConfigureAwait(false))
            {
                foreach (var schedule in tenant.Schedules ?? [])
                {
                    targets.Add(new ScheduleRef(tenant.TenantId, schedule.ItemId));
                }
            }

            targets.UnionWith(SchedulesWithAJob());
            await ApplyManyAsync(targets, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Applies each of <paramref name="schedules"/> (a few at once). Throws <see cref="ScheduleApplyIncompleteException"/>
        /// listing the ones that failed, so a retry can apply just those.
        /// </summary>
        public async Task ApplyManyAsync(IReadOnlyCollection<ScheduleRef> schedules, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(schedules);
            EnsureZoneData();
            var failures = new List<Exception>();
            var failed = new List<ScheduleRef>();
            await Parallel.ForEachAsync(
                schedules,
                new ParallelOptions { MaxDegreeOfParallelism = _reseedParallelism, CancellationToken = cancellationToken },
                async (target, ct) =>
                {
                    try
                    {
                        await ApplyScheduleAsync(target.TenantId, target.ScheduleId, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        LogApplyFailed(_logger, ex, target.ScheduleId, target.TenantId);
                        lock (failures)
                        {
                            failures.Add(ex);
                            failed.Add(target);
                        }
                    }
                }).ConfigureAwait(false);

            if (failures.Count > 0)
            {
                throw new ScheduleApplyIncompleteException(failed, failures);
            }
        }

        /// <summary>The (tenant, schedule) of every recurring job in the shared storage, read from the job's arguments
        /// (ids contain dashes, so the job id cannot be split).</summary>
        private List<ScheduleRef> SchedulesWithAJob()
        {
            var result = new List<ScheduleRef>();
            using var connection = _jobStorage.GetConnection();
            foreach (var job in connection.GetRecurringJobs())
            {
                if (job.Job is { } call
                    && call.Type == typeof(SchedulePublisherService)
                    && call.Method.Name == nameof(SchedulePublisherService.Publish)
                    && call.Args.Count == 2
                    && call.Args[0] is string scheduleId
                    && call.Args[1] is string tenantId)
                {
                    result.Add(new ScheduleRef(tenantId, scheduleId));
                }
                else
                {
                    LogUnknownJob(_logger, job.Id);
                }
            }

            return result;
        }

        /// <summary>
        /// Takes the schedule's lock, waiting while another replica holds it. Redis down or the wait over: throws, so
        /// nothing is applied and the work is retried.
        /// </summary>
        private async Task<ILockHandle> AcquireAsync(string tenantId, string scheduleId, CancellationToken cancellationToken)
        {
            var key = LockKey(tenantId, scheduleId);
            var started = _timeProvider.GetTimestamp();
            var delay = _firstRetryDelay;
            while (true)
            {
                var handle = await _locks.TryAcquireAsync(key, _options.LockTtl, cancellationToken).ConfigureAwait(false);
                if (handle is not null)
                {
                    return handle;
                }

                if (_timeProvider.GetElapsedTime(started) >= _options.LockWait)
                {
                    LogLockUnavailable(_logger, scheduleId, tenantId);
                    throw new ScheduleLockUnavailableException(tenantId, scheduleId, lost: false);
                }

                await Task.Delay(delay, _timeProvider, cancellationToken).ConfigureAwait(false);
                delay = delay * 2 < _maxRetryDelay ? delay * 2 : _maxRetryDelay;
            }
        }

        private void EnsureZoneData()
        {
            if (!_zoneDataAvailable)
            {
                LogZoneDataMissing(_logger);
                throw new TimeZoneDataMissingException(
                    "No time zone data (Asia/Dhaka does not resolve): schedules are neither reseeded nor removed. Install tzdata.");
            }
        }

        /// <summary>Right before the write: an owner-checked extend proves the lock is still ours, and gives the write a
        /// full ttl. A lock that expired while the read was slow means another replica may have applied since.</summary>
        private async Task EnsureStillHeldAsync(ILockHandle handle, string tenantId, string scheduleId)
        {
            if (!await handle.ExtendAsync(_options.LockTtl).ConfigureAwait(false))
            {
                LogLockLost(_logger, scheduleId, tenantId);
                throw new ScheduleLockUnavailableException(tenantId, scheduleId, lost: true);
            }
        }

        [LoggerMessage(Level = LogLevel.Information, Message = "Schedule {ScheduleId} (tenant {TenantId}) is {State}; its recurring job is removed.")]
        private static partial void LogRemoved(ILogger logger, string scheduleId, string tenantId, string state);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Schedule {ScheduleId} (tenant {TenantId}): lock ran out during the write (attempt {Attempt}); applying again.")]
        private static partial void LogLockLostDuringWrite(ILogger logger, string scheduleId, string tenantId, int attempt);

        [LoggerMessage(Level = LogLevel.Error, Message = "Schedule {ScheduleId} (tenant {TenantId}) has invalid cron {Cron}; not registered.")]
        private static partial void LogInvalidCron(ILogger logger, string scheduleId, string tenantId, string? cron);

        [LoggerMessage(Level = LogLevel.Error, Message = "No time zone data in this image (Asia/Dhaka does not resolve): the scheduler refuses to reseed, add or remove jobs. Install tzdata.")]
        private static partial void LogZoneDataMissing(ILogger logger);

        [LoggerMessage(Level = LogLevel.Error, Message = "Schedule {ScheduleId} (tenant {TenantId}) has unknown time zone {TimeZone}; not registered.")]
        private static partial void LogUnknownZone(ILogger logger, string scheduleId, string tenantId, string? timeZone);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Scheduler reseed could not apply schedule {ScheduleId} (tenant {TenantId}).")]
        private static partial void LogApplyFailed(ILogger logger, Exception exception, string scheduleId, string tenantId);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Recurring job {RecurringJobId} is not a schedule job; left as it is.")]
        private static partial void LogUnknownJob(ILogger logger, string recurringJobId);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Schedule {ScheduleId} (tenant {TenantId}): lock not taken; nothing applied, will be retried.")]
        private static partial void LogLockUnavailable(ILogger logger, string scheduleId, string tenantId);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Schedule {ScheduleId} (tenant {TenantId}): lock lost before the write; nothing applied, will be retried.")]
        private static partial void LogLockLost(ILogger logger, string scheduleId, string tenantId);
    }
}
