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
