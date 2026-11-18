using Hangfire.Server;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Scheduler.DomainService.Utils;

namespace Scheduler.DomainService.Services
{
    /// <summary>
    /// One claim per occurrence of a recurring job, in <c>blocks_logic_scheduler.scheduler.occurrences</c> (not
    /// <c>hangfire.*</c>, which Hangfire.Mongo's migrations own). A unique insert on <c>_id</c> is the claim; it
    /// expires after <see cref="Retention"/>. Mongo is the store Hangfire itself needs, so the claim adds no new
    /// dependency.
    /// </summary>
    public sealed class OccurrenceClaims
    {
        public const string CollectionName = "scheduler.occurrences";

        /// <summary>Kept long enough to cover any requeue of a run (invisibility timeout, an aborted deploy).</summary>
        public static readonly TimeSpan Retention = TimeSpan.FromHours(6);

        private readonly IMongoCollection<BsonDocument> _claims;
        private readonly Lazy<bool> _index;

        public OccurrenceClaims(IMongoDatabase database)
        {
            ArgumentNullException.ThrowIfNull(database);
            _claims = database.GetCollection<BsonDocument>(CollectionName);
            _index = new Lazy<bool>(CreateIndex, LazyThreadSafetyMode.ExecutionAndPublication);
        }

        /// <summary>True when this run is the first for <paramref name="key"/>.</summary>
        public bool TryClaim(string key, string owner, DateTime nowUtc)
        {
            _ = _index.Value;
            try
            {
                _claims.InsertOne(new BsonDocument
                {
                    { "_id", key },
                    { "Owner", owner },
                    { "ClaimedUtc", DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc) },
                });
                return true;
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                return false;
            }
        }

        /// <summary>Gives the occurrence back (a failed run, so Hangfire's retry can send); only the owner can.</summary>
        public void Release(string key, string owner) =>
            _claims.DeleteOne(new BsonDocument { { "_id", key }, { "Owner", owner } });

        private bool CreateIndex()
        {
            _claims.Indexes.CreateOne(new CreateIndexModel<BsonDocument>(
                Builders<BsonDocument>.IndexKeys.Ascending("ClaimedUtc"),
                new CreateIndexOptions { Name = "ClaimedUtc_ttl", ExpireAfter = Retention }));
            return true;
        }
    }

    /// <summary>
    /// The "sent" marker of the run in progress. <see cref="OccurrenceGuardFilter"/> starts one per guarded run (it also
    /// keeps it in the job's context items); the publisher calls <see cref="Mark"/> right after a successful send.
    /// <see cref="OccurrenceGuardFilter.OnPerformed"/> keeps the claim of a run that sent, whatever threw afterwards.
    /// Outside a guarded run (a direct call) <see cref="Mark"/> does nothing.
    /// </summary>
    public sealed class OccurrenceSent
    {
        private static readonly AsyncLocal<OccurrenceSent?> _current = new();

        private volatile bool _sent;

        public bool IsSent => _sent;

        internal static OccurrenceSent Begin() => _current.Value = new OccurrenceSent();

        internal static void End() => _current.Value = null;

        /// <summary>Records that the run's message or webhook call went out.</summary>
        public static void Mark()
        {
            if (_current.Value is { } current)
            {
                current._sent = true;
            }
        }
    }

    /// <summary>
    /// Runs before every recurring-job fire. A run whose occurrence (<c>RecurringJobId</c> + <c>Time</c>) is already
    /// claimed is skipped, so a job Hangfire requeues (invisibility timeout, an aborted deploy) never sends twice. A
    /// first run that starts more than <see cref="SchedulerOptions.MaxStartDelay"/> after its occurrence is
    /// skipped too, as a misfire. A run that fails before sending gives its claim back, so Hangfire's automatic retry still sends; one that fails after the send (<see cref="OccurrenceSent"/>) keeps it.
    /// Skipped runs end in Deleted. Jobs without those parameters (not from a recurring job) are left alone.
    /// </summary>
    public sealed partial class OccurrenceGuardFilter(
        OccurrenceClaims claims, TimeProvider timeProvider, ILogger<OccurrenceGuardFilter> logger, TimeSpan? maxStartDelay = null)
        : IServerFilter
    {
        private const string _claimItem = "Scheduler.OccurrenceClaim";

        private const string _sentItem = "Scheduler.OccurrenceSent";

        private readonly TimeSpan _maxStartDelay = maxStartDelay ?? new SchedulerOptions().MaxStartDelay;

        public void OnPerforming(PerformingContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            var recurringJobId = context.GetJobParameter<string>("RecurringJobId");
            var time = context.GetJobParameter<long?>("Time");
            if (string.IsNullOrEmpty(recurringJobId) || time is null)
            {
                return;
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var occurrence = DateTimeOffset.FromUnixTimeSeconds(time.Value).UtcDateTime;
            var isRetry = context.GetJobParameter<int>("RetryCount") > 0;
            if (!isRetry && now - occurrence > _maxStartDelay)
            {
                LogLate(logger, recurringJobId, occurrence, (now - occurrence).TotalSeconds);
                context.Canceled = true;
                return;
            }

            var key = recurringJobId + "|" + time.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var owner = context.BackgroundJob.Id + ":" + Guid.NewGuid().ToString("N");
            if (!claims.TryClaim(key, owner, now))
            {
                LogAlreadyFired(logger, recurringJobId, occurrence, context.BackgroundJob.Id);
                context.Canceled = true;
                return;
            }

            context.Items[_claimItem] = (key, owner);
            context.Items[_sentItem] = OccurrenceSent.Begin();
        }

        public void OnPerformed(PerformedContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            var sent = context.Items.TryGetValue(_sentItem, out var marker) && marker is OccurrenceSent { IsSent: true };
            OccurrenceSent.End();

            // Give the claim back only when nothing was sent: a retry after a send would send the occurrence twice.
            if (!sent && context.Exception is not null && !context.ExceptionHandled
                && context.Items.TryGetValue(_claimItem, out var item) && item is (string key, string owner))
            {
                claims.Release(key, owner);
            }
        }

        [LoggerMessage(EventId = 2201, EventName = "SchedulerOccurrenceSkippedLate", Level = LogLevel.Warning,
            Message = "Scheduler occurrence skipped, started late: {RecurringJobId} occurrence {Occurrence:o}, started {DelaySeconds} s late.")]
        private static partial void LogLate(ILogger logger, string recurringJobId, DateTime occurrence, double delaySeconds);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Recurring job {RecurringJobId}: occurrence {Occurrence:o} was already fired; run of job {JobId} skipped.")]
        private static partial void LogAlreadyFired(ILogger logger, string recurringJobId, DateTime occurrence, string jobId);
    }
}
