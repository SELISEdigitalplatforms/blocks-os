using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Tests.Infrastructure;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using static DataGateway.DomainService.Tests.Transactions.TransactionTestBed;

namespace DataGateway.DomainService.Tests.Transactions;

/// <summary>
/// The engine inside and outside a batch transaction (spec §6.5, C10, C16, C17, C6) on a one-node replica set.
/// </summary>
[Collection("MongoReplicaSet")]
public class EngineInTransactionTests
{
    private readonly MongoReplicaSetFixture _fixture;
    private readonly TransactionTestBed _bed;

    public EngineInTransactionTests(MongoReplicaSetFixture fixture)
    {
        _fixture = fixture;
        _bed = new TransactionTestBed(fixture.CreateDatabase());
    }

    private static DeleteManyCommand DeleteByTag(string tag, bool hard = false) =>
        new("deletePersons", Where("Tag", tag), hard, BoundByReadRules: true);

    // ---- C17: bulk delete ----

    [Fact]
    public async Task AtomicDelete_ReadsAllMatchesInOnePass_ArchivesThem_AndDeletesOnce()
    {
        await _bed.SeedAsync(1203, "del");
        await _bed.SeedAsync(4, "keep");
        var recording = new RecordingRepository(_bed.Repository);

        var response = await _bed.Transactions.RunAtomicAsync(
            _ => _bed.Engine(recording).DeleteManyAsync(Person(), DeleteByTag("del")), CancellationToken.None);

        response.Acknowledged.Should().BeTrue();
        response.TotalImpactedData.Should().Be(1203);
        recording.BatchReads.Should().ContainSingle().Which.Should().Be(1203);
        recording.DeleteManyCalls.Should().Be(1);
        _bed.Count().Should().Be(4);
        _bed.Count("ObjectAuditLogs").Should().Be(1203);
        _bed.Queue.Items.Should().HaveCount(2);
        await _bed.Queue.RunAllAsync();
        _bed.Published.Should().Equal("Deleted-chunks:1203");
    }

    [Fact]
    public async Task AtomicDelete_RolledBack_RestoresTheRows_AndDropsTheArchiveRows()
    {
        await _bed.SeedAsync(600, "del");

        var act = () => _bed.Transactions.RunAtomicAsync<int>(async _ =>
        {
            await _bed.Engine().DeleteManyAsync(Person(), DeleteByTag("del"));
            throw new GatewayException("NOT_FOUND", "a later operation failed");
        }, CancellationToken.None);

        await act.Should().ThrowAsync<GatewayException>();
        _bed.Count().Should().Be(600);
        _bed.Count("ObjectAuditLogs").Should().Be(0);
        _bed.Queue.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task AtomicHardDelete_WritesNoArchiveRows()
    {
        await _bed.SeedAsync(5, "del");

        await _bed.Transactions.RunAtomicAsync(
            _ => _bed.Engine().DeleteManyAsync(Person(), DeleteByTag("del", hard: true)), CancellationToken.None);

        _bed.Count().Should().Be(0);
        _bed.Count("ObjectAuditLogs").Should().Be(0);
    }

    [Fact]
    public async Task AtomicDelete_NoMatch_ReturnsTodaysNotFound()
    {
        await _bed.SeedAsync(2, "other");

        var response = await _bed.Transactions.RunAtomicAsync(
            _ => _bed.Engine().DeleteManyAsync(Person(), DeleteByTag("none")), CancellationToken.None);

        response.Should().BeOfType<NotFoundActionResponse>();
        response.Acknowledged.Should().BeFalse();
        _bed.Queue.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task AtomicDelete_SeesARowInsertedEarlierInTheSameTransaction()
    {
        var response = await _bed.Transactions.RunAtomicAsync(async _ =>
        {
            await _bed.Engine().InsertAsync(Person(), new InsertCommand("insertPerson",
                new Lazy<Dictionary<string, object?>>(() => new() { ["Name"] = "n", ["Tag"] = "fresh" })));
            return await _bed.Engine().DeleteManyAsync(Person(), DeleteByTag("fresh"));
        }, CancellationToken.None);

        response.TotalImpactedData.Should().Be(1);
        _bed.Count().Should().Be(0);
        _bed.Count("ObjectAuditLogs").Should().Be(1);
    }

    [Fact]
    public async Task PinnedNonAtomicDelete_KeepsItsFiveHundredDocumentBatches()
    {
        await _bed.SeedAsync(1001, "del");
        var recording = new RecordingRepository(_bed.Repository);

        var response = await _bed.Transactions.RunPinnedAsync(
            () => _bed.Engine(recording).DeleteManyAsync(Person(), DeleteByTag("del")));

        response.TotalImpactedData.Should().Be(1001);
        recording.BatchReads.Where(c => c > 0).Should().Equal(500, 500, 1);
        recording.DeleteManyCalls.Should().Be(3);
    }

    // ---- C16: upsert ----

    [Fact]
    public async Task AtomicUpsert_DuplicateId_DoesNotFallBackToUpdate_ButConflicts()
    {
        await _bed.SeedAsync(1, "up");
        var racing = new RecordingRepository(_bed.Repository) { HideExistingById = true };
        var calls = 0;

        var act = () => _bed.Transactions.RunAtomicAsync(_ =>
        {
            calls++;
            return _bed.Engine(racing).UpsertAsync(Person(), new UpsertCommand("upsertPerson", "up-0",
                new Lazy<Dictionary<string, object?>>(() => new() { ["Name"] = "changed" })));
        }, CancellationToken.None);

        (await act.Should().ThrowAsync<GatewayTransactionException>()).Which.Kind.Should().Be(GatewayTransactionFailure.Conflict);
        calls.Should().Be(MongoGatewayTransactions.MaxAttempts, "a lost race retries the whole batch");
        (await _bed.Coll().Find(new BsonDocument("_id", "up-0")).FirstAsync())["Name"].AsString.Should().Be("n0");
    }

    [Fact]
    public async Task SingleUpsert_DuplicateId_KeepsItsUpdateFallback()
    {
        await _bed.SeedAsync(1, "up");
        var racing = new RecordingRepository(_bed.Repository) { HideExistingById = true };

        var result = await _bed.Engine(racing).UpsertAsync(Person(), new UpsertCommand("upsertPerson", "up-0",
            new Lazy<Dictionary<string, object?>>(() => new() { ["Name"] = "changed" })));

        result.Created.Should().BeFalse();
        (await _bed.Coll().Find(new BsonDocument("_id", "up-0")).FirstAsync())["Name"].AsString.Should().Be("changed");
    }

    [Fact]
    public async Task AtomicUpsert_InsertThenUpdate_InOneTransaction()
    {
        var (created, updated) = await _bed.Transactions.RunAtomicAsync(async _ =>
        {
            var first = await _bed.Engine().UpsertAsync(Person(), new UpsertCommand("upsertPerson", "e-1",
                new Lazy<Dictionary<string, object?>>(() => new() { ["Name"] = "x" })));
            var second = await _bed.Engine().UpsertAsync(Person(), new UpsertCommand("upsertPerson", "e-1",
                new Lazy<Dictionary<string, object?>>(() => new() { ["Name"] = "y" })));
            return (first.Created, second.Created);
        }, CancellationToken.None);

        created.Should().BeTrue();
        updated.Should().BeFalse();
        (await _bed.Coll().Find(new BsonDocument("_id", "e-1")).FirstAsync())["Name"].AsString.Should().Be("y");
    }

    // ---- C10: no scope = today's behaviour ----

    [Fact]
    public async Task SingleRoutes_WithoutAScope_SendNoHelloSessionOrTransaction()
    {
        var commands = new List<BsonDocument>();
        var settings = _fixture.Client.Settings.Clone();
        settings.ApplicationName = "c10-" + Guid.NewGuid().ToString("N");
        settings.ClusterConfigurator = cb => cb.Subscribe<CommandStartedEvent>(e =>
        {
            lock (commands)
                commands.Add(e.Command.DeepClone().AsBsonDocument);
        });
        using var client = new MongoClient(settings);
        var bed = new TransactionTestBed(client.GetDatabase("db_" + Guid.NewGuid().ToString("N")));
        await bed.SeedAsync(3, "c10");
        lock (commands)
            commands.Clear();

        var engine = bed.Engine();
        await engine.InsertAsync(Person(), Insert("a"));
        await engine.UpdateManyAsync(Person(), new UpdateManyCommand("updatePersons", Where("Tag", "c10"),
            new Lazy<Dictionary<string, object?>>(() => new() { ["Name"] = "u" })));
        await engine.UpsertAsync(Person(), new UpsertCommand("upsertPerson", "p-1",
            new Lazy<Dictionary<string, object?>>(() => new() { ["Name"] = "p" })));
        await engine.DeleteManyAsync(Person(), DeleteByTag("c10"));

        GatewayWriteScope.Current.Should().BeNull();
        bed.Queue.Items.Should().NotBeEmpty("after-write work is enqueued at once, as today");
        List<BsonDocument> sent;
        lock (commands)
            sent = commands.ToList();
        sent.Should().NotBeEmpty();
        sent.Select(c => c.GetElement(0).Name).Should().NotContain(["hello", "isMaster", "ismaster", "commitTransaction", "abortTransaction"]);
        sent.Should().NotContain(c => c.Contains("startTransaction") || c.Contains("autocommit"));
        sent.Select(c => c.GetElement(0).Name).Should().NotContain("aggregate", "distinct and the bulk delete stay as today");
    }

    // ---- C6: lifetime ----

    [Fact]
    public async Task LifetimeLimitExceeded_IsATimeout_NotRetried_NothingWritten()
    {
        var admin = _fixture.Client.GetDatabase("admin");
        var previous = (await admin.RunCommandAsync<BsonDocument>(new BsonDocument { { "getParameter", 1 }, { "transactionLifetimeLimitSeconds", 1 } }))
            ["transactionLifetimeLimitSeconds"];
        await admin.RunCommandAsync<BsonDocument>(new BsonDocument { { "setParameter", 1 }, { "transactionLifetimeLimitSeconds", 1 } });
        var calls = 0;
        try
        {
            var act = () => _bed.Transactions.RunAtomicAsync(async _ =>
            {
                calls++;
                await _bed.Engine().InsertAsync(Person(), Insert("slow"));
                await Task.Delay(TimeSpan.FromSeconds(4));
                await _bed.Engine().InsertAsync(Person(), Insert("late"));
                return 0;
            }, CancellationToken.None);

            (await act.Should().ThrowAsync<GatewayTransactionException>()).Which.Kind.Should().Be(GatewayTransactionFailure.Timeout);
        }
        finally
        {
            await admin.RunCommandAsync<BsonDocument>(new BsonDocument { { "setParameter", 1 }, { "transactionLifetimeLimitSeconds", previous } });
        }

        calls.Should().Be(1);
        _bed.Count().Should().Be(0);
        _bed.Queue.Items.Should().BeEmpty();
    }

    /// <summary>Records batch reads and deletes; can hide an existing row from the upsert's existence check (a lost race).</summary>
    private sealed class RecordingRepository(IGqlDbRepository inner) : IGqlDbRepository
    {
        public List<int> BatchReads { get; } = new();
        public int DeleteManyCalls { get; private set; }
        public bool HideExistingById { get; init; }

        public async Task<DocumentBatch> GetItemsBatchAsync(string collectionName, BsonDocument filter, BsonDocument sort, int maxDocs, long maxBytes)
        {
            var batch = await inner.GetItemsBatchAsync(collectionName, filter, sort, maxDocs, maxBytes);
            BatchReads.Add(batch.Documents.Count);
            return batch;
        }

        public Task<ActionResponse> DeleteManyAsync(string collectionName, BsonDocument filter)
        {
            DeleteManyCalls++;
            return inner.DeleteManyAsync(collectionName, filter);
        }

        public Task<BsonDocument?> GetItemAsync(string collectionName, string id) =>
            HideExistingById ? Task.FromResult<BsonDocument?>(null) : inner.GetItemAsync(collectionName, id);

        public Task<BsonDocument?> GetItemAsync(string collectionName, FilterDefinition<BsonDocument> filter) => inner.GetItemAsync(collectionName, filter);
        public Task<List<BsonDocument>> GetItemsAsync(string collectionName, FilterDefinition<BsonDocument> filter, BsonDocument? sort = null, BsonDocument? projection = null, int skip = 0, int limit = 10) =>
            inner.GetItemsAsync(collectionName, filter, sort, projection, skip, limit);
        public Task<long> CountAsync(string collectionName, FilterDefinition<BsonDocument> filter) => inner.CountAsync(collectionName, filter);
        public Task<List<BsonValue>> GetDistinctValuesAsync(string collectionName, string fieldName, IReadOnlyCollection<BsonValue> values) =>
            inner.GetDistinctValuesAsync(collectionName, fieldName, values);
        public Task<List<BsonValue>> GetDistinctValuesAsync(string collectionName, string fieldName, IReadOnlyCollection<BsonValue> values, BsonDocument condition) =>
            inner.GetDistinctValuesAsync(collectionName, fieldName, values, condition);
        public Task<List<BsonValue>> GetDistinctValuesInDefaultDatabaseAsync(string collectionName, string fieldName, IReadOnlyCollection<BsonValue> values, BsonDocument? condition) =>
            inner.GetDistinctValuesInDefaultDatabaseAsync(collectionName, fieldName, values, condition);
        public Task<(List<BsonDocument> items, long count)> GetItemsWithCountAsync(string collectionName, FilterDefinition<BsonDocument> filter, BsonDocument? sort = null, BsonDocument? projection = null, int skip = 0, int limit = 10) =>
            inner.GetItemsWithCountAsync(collectionName, filter, sort, projection, skip, limit);
        public Task<BsonDocument> InsertAsync(string collectionName, BsonDocument data) => inner.InsertAsync(collectionName, data);
        public Task<BulkActionResponse> InsertManyAsync(string collectionName, List<BsonDocument> data) => inner.InsertManyAsync(collectionName, data);
        public Task<ActionResponse> UpdateAsync(string collectionName, BsonDocument filter, BsonDocument data) => inner.UpdateAsync(collectionName, filter, data);
        public Task<ActionResponse> UpdateManyAsync(string collectionName, BsonDocument filter, BsonDocument data) => inner.UpdateManyAsync(collectionName, filter, data);
        public Task<ActionResponse> DeleteAsync(string collectionName, BsonDocument filter) => inner.DeleteAsync(collectionName, filter);
        public Task<List<CollectionsDataCount>> GetCollectionsDataCount(Dictionary<string, string> collectionToSchemaNameMap, FilterDefinition<BsonDocument>? filter = null) =>
            inner.GetCollectionsDataCount(collectionToSchemaNameMap, filter);
    }
}
