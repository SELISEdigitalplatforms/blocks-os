using Hangfire.Mongo;
using Hangfire.Mongo.Migration.Strategies;
using Hangfire.Mongo.Migration.Strategies.Backup;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Scheduler.DomainService.Utils
{
    /// <summary>
    /// Scheduler.Worker's Hangfire storage (design §9.2): Hangfire.Mongo in its own database on the existing cluster,
    /// shared by every replica, so a recurring job fires once per occurrence whatever the replica count. The old
    /// scheduler kept its jobs in memory and wrote nothing to Mongo, so this database is new and additive.
    /// </summary>
    public static class SchedulerHangfireStorage
    {
        public const string DatabaseName = "blocks_logic_scheduler";

        /// <summary>Hangfire.Mongo's default prefix: every collection is <c>hangfire.*</c>.</summary>
        public const string CollectionPrefix = "hangfire";

        /// <summary>
        /// Queue polling when change streams are not available. Hangfire.Mongo's 15 s default would make a schedule fire
        /// up to 15 s late; a poll is one indexed query.
        /// </summary>
        public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

        /// <summary>Hangfire's default; with Ignorable misfires an occurrence fires if seen within twice this.</summary>
        public static readonly TimeSpan SchedulePollingInterval = TimeSpan.FromSeconds(15);

        /// <summary>
        /// A first run that starts later than this after its occurrence is a misfire and is skipped
        /// (<see cref="Services.OccurrenceGuardFilter"/>): twice the polling interval (Hangfire's misfire precision) plus
        /// slack for the queue.
        /// </summary>
        public static readonly TimeSpan MaxStartDelay = TimeSpan.FromMinutes(1);

        /// <summary>
        /// Above the webhook call's 30 s timeout, so a stopping replica lets a running fire finish instead of aborting
        /// it (an aborted run is requeued and would otherwise send again).
        /// </summary>
        public static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(45);

        /// <summary>The server settings of Scheduler.Worker.</summary>
        public static void ConfigureServer(Hangfire.BackgroundJobServerOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            // A fire is one Mongo read and one send or webhook call; five per replica is plenty.
            options.WorkerCount = 5;
            options.SchedulePollingInterval = SchedulePollingInterval;
            options.ShutdownTimeout = ShutdownTimeout;
        }

        /// <summary>The occurrence claims, in the same database as the Hangfire storage.</summary>
        public static Services.OccurrenceClaims CreateClaims(string connectionString, string databaseName = DatabaseName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
#pragma warning disable CA2000 // The client lives as long as the claims: the process.
            return new Services.OccurrenceClaims(new MongoClient(connectionString).GetDatabase(databaseName));
#pragma warning restore CA2000
        }

        /// <summary>
        /// <see cref="CheckQueuedJobsStrategy.Watch"/> (change streams) needs a replica set or a sharded cluster;
        /// a standalone mongod gets <see cref="CheckQueuedJobsStrategy.Poll"/>.
        /// </summary>
        public static CheckQueuedJobsStrategy QueuedJobsStrategyFor(BsonDocument hello)
        {
            ArgumentNullException.ThrowIfNull(hello);
            var replicaSet = hello.Contains("setName");
            var mongos = hello.TryGetValue("msg", out var msg) && msg.IsString && msg.AsString == "isdbgrid";
            return replicaSet || mongos ? CheckQueuedJobsStrategy.Watch : CheckQueuedJobsStrategy.Poll;
        }

        /// <summary>Asks the server (<c>hello</c>) what it is.</summary>
        public static CheckQueuedJobsStrategy DetectQueuedJobsStrategy(IMongoClient client)
        {
            ArgumentNullException.ThrowIfNull(client);
            var hello = client.GetDatabase("admin").RunCommand<BsonDocument>(new BsonDocument("hello", 1));
            return QueuedJobsStrategyFor(hello);
        }

        public static MongoStorageOptions CreateOptions(CheckQueuedJobsStrategy strategy)
        {
            var options = new MongoStorageOptions
            {
                Prefix = CollectionPrefix,
                CheckQueuedJobsStrategy = strategy,
                CheckConnection = true,
                // Several replicas may start at once; Hangfire.Mongo serialises the migration with its own lock.
                MigrationOptions = new MongoMigrationOptions
                {
                    MigrationStrategy = new MigrateMongoMigrationStrategy(),
                    BackupStrategy = new CollectionMongoBackupStrategy(),
                },
            };

            if (strategy == CheckQueuedJobsStrategy.Poll)
            {
                options.QueuePollInterval = PollInterval;
            }

            return options;
        }

        /// <summary>The storage on <paramref name="connectionString"/>'s cluster, database <paramref name="databaseName"/>.</summary>
        public static MongoStorage Create(string connectionString, string databaseName = DatabaseName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
            ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
#pragma warning disable CA2000 // The client lives as long as the storage: the process.
            var client = new MongoClient(connectionString);
#pragma warning restore CA2000
            return new MongoStorage(client, databaseName, CreateOptions(DetectQueuedJobsStrategy(client)));
        }
    }
}
