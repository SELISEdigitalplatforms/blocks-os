using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Hangfire;
using Hangfire.Mongo;
using MongoDB.Bson;
using MongoDB.Driver;
using Scheduler.DomainService.Services;
using Scheduler.DomainService.Utils;

namespace Workers.Tests.SchedulerHost;

/// <summary>
/// The Hangfire storage of Scheduler.Worker: its own database <c>blocks_logic_scheduler</c> on the existing cluster,
/// queued jobs watched (change streams) on a replica set or mongos and polled otherwise. Real mongod (EphemeralMongo).
/// </summary>
[Collection(SchedulerCollection.Name)]
public sealed class SchedulerStorageTests
{
    [Fact]
    public void Database_is_blocks_logic_scheduler()
    {
        SchedulerHangfireStorage.DatabaseName.Should().Be("blocks_logic_scheduler");
    }

    [Fact]
    public void Hello_from_a_replica_set_member_or_mongos_watches_and_anything_else_polls()
    {
        SchedulerHangfireStorage.QueuedJobsStrategyFor(new BsonDocument { { "isWritablePrimary", true }, { "setName", "rs0" } })
            .Should().Be(CheckQueuedJobsStrategy.Watch);
        SchedulerHangfireStorage.QueuedJobsStrategyFor(new BsonDocument { { "isWritablePrimary", true }, { "msg", "isdbgrid" } })
            .Should().Be(CheckQueuedJobsStrategy.Watch);
        SchedulerHangfireStorage.QueuedJobsStrategyFor(new BsonDocument { { "isWritablePrimary", true } })
            .Should().Be(CheckQueuedJobsStrategy.Poll);
    }

    [Fact]
    public void A_standalone_mongod_is_polled()
    {
        // The shared test mongod is standalone (MongoIntegrationFixture: UseSingleNodeReplicaSet = false).
        var client = new MongoClient(MongoIntegrationFixture.ConnectionString);

        SchedulerHangfireStorage.DetectQueuedJobsStrategy(client).Should().Be(CheckQueuedJobsStrategy.Poll);
        SchedulerHangfireStorage.CreateOptions(CheckQueuedJobsStrategy.Poll).CheckQueuedJobsStrategy.Should().Be(CheckQueuedJobsStrategy.Poll);
    }

    [Fact]
    public void A_single_node_replica_set_is_watched()
    {
        using var runner = EphemeralMongoServer.Start(singleNodeReplicaSet: true);
        var client = new MongoClient(runner.ConnectionString);

        SchedulerHangfireStorage.DetectQueuedJobsStrategy(client).Should().Be(CheckQueuedJobsStrategy.Watch);
    }

    [Fact]
    public void Hangfire_writes_only_its_own_prefixed_collections_in_its_own_database()
    {
        // A mongod of its own: test classes running alongside create databases on the shared one.
        using var server = EphemeralMongoServer.Start();
        var client = new MongoClient(server.ConnectionString);
        const string hangfireDatabase = "hf_test";
        const string tenantId = "tenant-1";
        var tenantDatabase = client.GetDatabase("tenant_test");
        var scheduleId = SchedulerWorld.NewScheduleId();
        tenantDatabase.GetCollection<Schedule>("Schedules").InsertOne(SchedulerWorld.Workflow(scheduleId));
        var databasesBefore = client.ListDatabaseNames().ToList();
        var tenantCollectionsBefore = tenantDatabase.ListCollectionNames().ToList();

        var storage = SchedulerHangfireStorage.Create(server.ConnectionString, hangfireDatabase);
        new RecurringJobManager(storage).AddOrUpdate<SchedulePublisherService>(
            $"{scheduleId}-{tenantId}", p => p.Publish(scheduleId, tenantId), "0 1 * * *", new RecurringJobOptions());

        // The server creates "config" by itself.
        client.ListDatabaseNames().ToList().Except(databasesBefore).Where(name => name != "config")
            .Should().Equal(hangfireDatabase);
        tenantDatabase.ListCollectionNames().ToList().Should().BeEquivalentTo(tenantCollectionsBefore);
        client.GetDatabase(hangfireDatabase).ListCollectionNames().ToList()
            .Should().NotBeEmpty().And.OnlyContain(name => name.StartsWith("hangfire.", StringComparison.Ordinal));
    }
}
