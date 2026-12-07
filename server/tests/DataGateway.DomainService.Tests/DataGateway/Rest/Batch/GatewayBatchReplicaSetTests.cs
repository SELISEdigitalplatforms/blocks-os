using System.Diagnostics;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.Rest;
using DataGateway.Rest.Batch;
using DataGateway.Rest.Entities;
using DataGateway.DomainService.Tests.Infrastructure;
using DataGateway.DomainService.Tests.Transactions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using static DataGateway.DomainService.Tests.Rest.BatchTestSupport;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Rest;

/// <summary>
/// Builds the batch service over the real engine and <see cref="MongoGatewayTransactions"/> of a
/// <see cref="TransactionTestBed"/>, with four public schemas: <c>Order</c>, <c>OrderLine</c>, <c>Customer</c> and
/// <c>Coded</c> (its <c>Code</c> is required).
/// </summary>
internal sealed class BatchBed
{
    private readonly Mock<IEntityModelProvider> _models = new();

    public BatchBed(IMongoDatabase db)
    {
        Tx = new TransactionTestBed(db);
        Use(Schema(schemaName: "Order", collectionName: "Orders",
            fields: [Field("ItemId"), Field("Name"), Field("CustomerId"), Field("Total", "Int")]));
        Use(Schema(schemaName: "OrderLine", collectionName: "OrderLines",
            fields: [Field("ItemId"), Field("OrderId"), Field("Qty", "Int")]));
        Use(Schema(schemaName: "Customer", collectionName: "Customers",
            fields: [Field("ItemId"), Field("LastOrderId")]));
        var code = Field("Code");
        code.RequiredOn = RequiredOn.Both;
        Use(Schema(schemaName: "Coded", collectionName: "Codeds",
            fields: [Field("ItemId"), Field("Name"), code]));
        Service = new GatewayBatchService(
            Tx.Engine(),
            new GatewayOperationSteps(_models.Object, Resolver(), Principals(), Options.Create(new RestLimits()),
                NullLogger<GatewayOperationSteps>.Instance),
            Tx.Transactions,
            Logger);
    }

    public TransactionTestBed Tx { get; }

    public ErrorRecordingLogger<GatewayBatchService> Logger { get; } = new();

    public GatewayBatchService Service { get; }

    private void Use(SchemaDefinitionExtended schema) =>
        _models.Setup(m => m.GetAsync(Tenant, schema.SchemaName)).ReturnsAsync(new EntityModel(schema, null));

    public Task<RestResult> RunAsync(string body) => Service.RunAsync(Request(), Json(body));

    public long Count(string collection) => Tx.Count(collection);

    public Task SeedAsync(string collection, params BsonDocument[] rows) => Tx.Coll(collection).InsertManyAsync(rows);

    public async Task<BsonDocument?> StoredAsync(string collection, string id) =>
        await Tx.Coll(collection).Find(new BsonDocument("_id", id)).FirstOrDefaultAsync();

    public static BsonDocument Row(string id, string name) =>
        new() { { "_id", id }, { "ItemId", id }, { "Name", name }, { "IsDeleted", false } };
}

/// <summary>
/// The batch end to end on a one-node replica set (spec §12): <see cref="GatewayBatchService"/>, the real engine and
/// the real <see cref="MongoGatewayTransactions"/>. Shows what the store holds afterwards, the after-write work
/// (events, webhooks, notifications) held until the commit and enqueued in operation order, the rollbacks, and the
/// commit faults injected through the session seam.
/// </summary>
[Collection("MongoReplicaSet")]
public sealed class GatewayBatchReplicaSetTests : IDisposable
{
    private const string Example1 = """
        { "operations": [
            { "id": "order", "op": "insert", "schema": "Order", "input": { "CustomerId": "c-42", "Total": 120 } },
            { "id": "lines", "op": "insert", "schema": "OrderLine", "input": [
                { "OrderId": { "$ref": "order.itemId" }, "Qty": 1 },
                { "OrderId": { "$ref": "order.itemId" }, "Qty": 2 } ] },
            { "id": "customer", "op": "update", "schema": "Customer",
              "where": { "ItemId": { "eq": "c-42" } }, "input": { "LastOrderId": { "$ref": "order.itemId" } } }
        ] }
        """;

    private readonly BatchBed _bed;
    private readonly Activity _activity;

    public GatewayBatchReplicaSetTests(MongoReplicaSetFixture fixture)
    {
        _bed = new BatchBed(fixture.CreateDatabase());
        _activity = new Activity("batch-rs-test").SetIdFormat(ActivityIdFormat.W3C).Start();
    }

    public void Dispose()
    {
        _activity.Dispose();
        ClearContext();
    }

    private Dictionary<string, object?> LogEntry() =>
        _activity.TagObjects.Where(t => t.Key == "GatewayOperation").Should().ContainSingle()
            .Which.Value.Should().BeOfType<Dictionary<string, object?>>().Subject;

    private Dictionary<string, object?> BatchLog() => (Dictionary<string, object?>)LogEntry()["Batch"]!;

    private Task SeedCustomerAsync() =>
        _bed.SeedAsync("Customers", new BsonDocument { { "_id", "c-42" }, { "ItemId", "c-42" }, { "IsDeleted", false } });

    [Fact]
    public async Task Example1_Atomic_Commits_RefsResolved_AfterWriteWorkInOrderAfterTheCommit()
    {
        await SeedCustomerAsync();

        var result = await _bed.RunAsync(Example1);

        result.StatusCode.Should().Be(200, Body(result).GetRawText());
        var body = Body(result);
        body.GetProperty("success").GetBoolean().Should().BeTrue();
        Statuses(body).Should().Equal("OK", "OK", "OK");
        var orderId = Result(body, 0).GetProperty("itemId").GetString()!;
        var lineIds = Result(body, 1).GetProperty("itemIds").EnumerateArray().Select(i => i.GetString()!).ToList();
        lineIds.Should().HaveCount(2);
        Result(body, 1).GetProperty("totalImpactedData").GetInt64().Should().Be(2);
        Result(body, 2).GetProperty("totalImpactedData").GetInt64().Should().Be(1);

        foreach (var lineId in lineIds)
            (await _bed.StoredAsync("OrderLines", lineId))!["OrderId"].AsString.Should().Be(orderId);
        (await _bed.StoredAsync("Customers", "c-42"))!["LastOrderId"].AsString.Should().Be(orderId);

        // H6: held during the transaction, enqueued once after the commit, in operation order.
        _bed.Tx.Sessions.CommitCalls.Should().Be(1);
        _bed.Tx.Queue.Items.Should().HaveCount(3);
        await _bed.Tx.Queue.RunAllAsync();
        _bed.Tx.Published.Should().Equal("Inserted:1", "Inserted:2", "Updated:1");

        BatchLog()["Outcome"].Should().Be("committed");
        BatchLog()["Attempts"].Should().Be(1);
        LogEntry()["DocumentCount"].Should().Be(4);
    }

    [Fact]
    public async Task Example2_Atomic_400_EveryCollectionUnchanged_NoAfterWriteWork()
    {
        await SeedCustomerAsync();

        var result = await _bed.RunAsync(Example1.Replace("""{ "OrderId": { "$ref": "order.itemId" }, "Qty": 2 }""",
            """{ "OrderId": { "$ref": "order.itemId" }, "Qty": 2, "Nope": 1 }"""));

        result.StatusCode.Should().Be(400);
        var body = Body(result);
        body.GetProperty("errorCode").GetString().Should().Be("VALIDATION_ERROR");
        body.GetProperty("fieldErrors")[0].GetProperty("field").GetString().Should().Be("[1].Nope");
        body.GetProperty("failedOperation").GetRawText().Should().Be("""{"index":1,"id":"lines"}""");
        Statuses(body).Should().Equal("ROLLED_BACK", "FAILED", "NOT_RUN");
        _bed.Count("Orders").Should().Be(0, "the order inserted before the failure is rolled back");
        _bed.Count("OrderLines").Should().Be(0);
        (await _bed.StoredAsync("Customers", "c-42"))!.Contains("LastOrderId").Should().BeFalse();
        _bed.Count("ObjectAuditLogs").Should().Be(0);
        _bed.Tx.Queue.Items.Should().BeEmpty();
        _bed.Tx.Sessions.CommitCalls.Should().Be(0);
    }

    /// <summary>Example 2 for a required field the engine checks: the row is named as the reader names it.</summary>
    [Fact]
    public async Task Example2_Atomic_ArrayRowMissingARequiredField_FieldNamesTheRow_NothingWritten()
    {
        var result = await _bed.RunAsync("""
            { "operations": [
                { "id": "first", "op": "insert", "schema": "Coded", "input": { "Name": "ok", "Code": "A" } },
                { "id": "arr", "op": "insert", "schema": "Coded", "input": [
                    { "Name": "row0", "Code": "B" },
                    { "Name": "row1" } ] },
                { "id": "last", "op": "insert", "schema": "Coded", "input": { "Name": "late", "Code": "C" } }
            ] }
            """);

        result.StatusCode.Should().Be(400, Body(result).GetRawText());
        var body = Body(result);
        body.GetProperty("errorCode").GetString().Should().Be("VALIDATION_ERROR");
        body.GetProperty("message").GetString().Should().StartWith("Item 1: ");
        var field = body.GetProperty("fieldErrors")[0];
        field.GetProperty("field").GetString().Should().Be("[1].Code");
        field.GetProperty("message").GetString().Should().StartWith("Item 1: ");
        field.GetProperty("validationType").GetString().Should().Be("Required");
        body.GetProperty("failedOperation").GetRawText().Should().Be("""{"index":1,"id":"arr"}""");
        Statuses(body).Should().Equal("ROLLED_BACK", "FAILED", "NOT_RUN");
        Result(body, 1).GetProperty("fieldErrors")[0].GetProperty("field").GetString().Should().Be("[1].Code");
        _bed.Count("Codeds").Should().Be(0);
    }

    [Fact]
    public async Task Example2_NonAtomic_ArrayRowMissingARequiredField_FieldNamesTheRow()
    {
        var result = await _bed.RunAsync("""
            { "atomic": false, "operations": [
                { "id": "arr", "op": "insert", "schema": "Coded", "input": [
                    { "Name": "row0", "Code": "B" },
                    { "Name": "row1" } ] },
                { "id": "after", "op": "insert", "schema": "Coded", "input": { "Name": "after", "Code": "C" } }
            ] }
            """);

        result.StatusCode.Should().Be(207, Body(result).GetRawText());
        var body = Body(result);
        Statuses(body).Should().Equal("FAILED", "OK");
        Result(body, 0).GetProperty("httpStatus").GetInt32().Should().Be(400);
        Result(body, 0).GetProperty("fieldErrors")[0].GetProperty("field").GetString().Should().Be("[1].Code");
        _bed.Count("Codeds").Should().Be(1, "the array is all or nothing; only the later insert is stored");
    }

    [Fact]
    public async Task C4_Atomic_EngineRefusal409_RollsBackAnEarlierSoftDeleteAndItsArchiveRows()
    {
        await _bed.SeedAsync("Orders", BatchBed.Row("o1", "old"), BatchBed.Row("o2", "old"));

        var result = await _bed.RunAsync("""
            { "operations": [
                { "op": "delete", "schema": "Order", "where": { "Name": { "eq": "old" } } },
                { "op": "insert", "schema": "Order", "input": { "ItemId": "dup", "Name": "a" } },
                { "op": "insert", "schema": "Order", "input": { "ItemId": "dup", "Name": "b" } }
            ] }
            """);

        result.StatusCode.Should().Be(409, Body(result).GetRawText());
        Statuses(Body(result)).Should().Equal("ROLLED_BACK", "ROLLED_BACK", "FAILED");
        _bed.Count("Orders").Should().Be(2);
        (await _bed.StoredAsync("Orders", "dup")).Should().BeNull();
        _bed.Count("ObjectAuditLogs").Should().Be(0);
        _bed.Tx.Queue.Items.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{ "id": "u", "op": "update", "schema": "Order", "where": { "Name": { "eq": "none" } }, "input": { "Name": "x" } }""", "UPDATE")]
    [InlineData("""{ "id": "u", "op": "delete", "schema": "Order", "where": { "Name": { "eq": "none" } } }""", "DELETE")]
    public async Task Example10_Atomic_ZeroMatch_404_InsertGone_NoArchiveRow_NoEvent(string zeroMatch, string action)
    {
        await _bed.SeedAsync("Orders", BatchBed.Row("o1", "kept"));

        var result = await _bed.RunAsync($$"""
            { "operations": [
                { "id": "a", "op": "insert", "schema": "Order", "input": { "Name": "n1" } },
                {{zeroMatch}},
                { "op": "insert", "schema": "Order", "input": { "Name": "n2" } }
            ] }
            """);

        result.StatusCode.Should().Be(404, Body(result).GetRawText());
        var body = Body(result);
        body.GetProperty("errorCode").GetString().Should().Be("NOT_FOUND");
        body.GetProperty("message").GetString().Should().Be(
            $"No data found to {action} or you don't have permission to {action} this record.");
        body.GetProperty("failedOperation").GetRawText().Should().Be("""{"index":1,"id":"u"}""");
        Statuses(body).Should().Equal("ROLLED_BACK", "FAILED", "NOT_RUN");
        _bed.Tx.Coll("Orders").CountDocuments(new BsonDocument("Name", "n1")).Should().Be(0);
        _bed.Count("Orders").Should().Be(1);
        _bed.Count("ObjectAuditLogs").Should().Be(0);
        _bed.Tx.Queue.Items.Should().BeEmpty();

        var entry = LogEntry();
        entry["FailureKind"].Should().Be(GatewayFailureKind.BadRequest);
        entry["FailureCode"].Should().Be("NOT_FOUND");
        entry["DocumentCount"].Should().Be(0);
        BatchLog()["Outcome"].Should().Be("rolled_back");
    }

    [Fact]
    public async Task ZeroMatch_ARecordInsertedEarlierInTheBatch_IsSeen_OK()
    {
        var result = await _bed.RunAsync("""
            { "operations": [
                { "op": "insert", "schema": "Order", "input": { "Name": "fresh" } },
                { "op": "update", "schema": "Order", "where": { "Name": { "eq": "fresh" } }, "input": { "Total": 5 } }
            ] }
            """);

        result.StatusCode.Should().Be(200, Body(result).GetRawText());
        (await _bed.Tx.Coll("Orders").Find(new BsonDocument("Name", "fresh")).FirstAsync())["Total"].AsInt32.Should().Be(5);
    }

    [Fact]
    public async Task Example10_NonAtomic_207_TheOthersSavedWithTheirEvents()
    {
        var result = await _bed.RunAsync("""
            { "atomic": false, "operations": [
                { "op": "insert", "schema": "Order", "input": { "Name": "n1" } },
                { "op": "update", "schema": "Order", "where": { "Name": { "eq": "none" } }, "input": { "Name": "x" } },
                { "op": "insert", "schema": "Order", "input": { "Name": "n2" } }
            ] }
            """);

        result.StatusCode.Should().Be(207);
        Statuses(Body(result)).Should().Equal("OK", "FAILED", "OK");
        _bed.Count("Orders").Should().Be(2);
        _bed.Tx.Sessions.Sessions.Should().Be(0, "no transaction for a batch that is not all-or-nothing");
        await _bed.Tx.Queue.RunAllAsync();
        _bed.Tx.Published.Should().Equal("Inserted:1", "Inserted:1");

        var entry = LogEntry();
        entry["ResponseStatus"].Should().Be("failed");
        entry["FailureKind"].Should().Be(GatewayFailureKind.BadRequest);
        entry["FailureCode"].Should().Be("NOT_FOUND");
        entry["FailureMessage"].Should().Be("1 of 3 operations failed");
        entry["DocumentCount"].Should().Be(2);
        BatchLog()["Outcome"].Should().Be("partial");
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 0)]
    public async Task H4_Delete_SoftWritesArchiveRowsInTheTransaction_HardWritesNone(bool hardDelete, int archived)
    {
        await _bed.SeedAsync("Orders", BatchBed.Row("o1", "old"), BatchBed.Row("o2", "old"), BatchBed.Row("o3", "keep"));

        var result = await _bed.RunAsync($$"""
            { "operations": [{ "op": "delete", "schema": "Order", "where": { "Name": { "eq": "old" } }, "hardDelete": {{(hardDelete ? "true" : "false")}} }] }
            """);

        result.StatusCode.Should().Be(200, Body(result).GetRawText());
        Result(Body(result), 0).GetProperty("totalImpactedData").GetInt64().Should().Be(2);
        _bed.Count("Orders").Should().Be(1);
        _bed.Count("ObjectAuditLogs").Should().Be(archived);
        _bed.Tx.Sessions.CommitCalls.Should().Be(1);
    }

    [Fact]
    public async Task Example7_Upsert_CreatesThenUpdates_InOneTransaction()
    {
        var result = await _bed.RunAsync("""
            { "operations": [
                { "id": "a", "op": "upsert", "schema": "Order", "itemId": "e-1", "input": { "Name": "x" } },
                { "op": "upsert", "schema": "Order", "itemId": { "$ref": "a.itemId" }, "input": { "Name": "y" } }
            ] }
            """);

        result.StatusCode.Should().Be(200, Body(result).GetRawText());
        var body = Body(result);
        Result(body, 0).GetProperty("created").GetBoolean().Should().BeTrue();
        Result(body, 1).GetProperty("created").GetBoolean().Should().BeFalse();
        Result(body, 1).GetProperty("itemId").GetString().Should().Be("e-1");
        (await _bed.StoredAsync("Orders", "e-1"))!["Name"].AsString.Should().Be("y");
        _bed.Count("Orders").Should().Be(1);
    }

    [Fact]
    public async Task CommitUnknown_ThenATimeoutOnTheCommitRetry_Is500OutcomeUnknown_NotInternalError()
    {
        _bed.Tx.Sessions.CommitFault = call => call == 1
            ? TransactionTestBed.CommandError(50, "MaxTimeMSExpired", MongoGatewayTransactions.UnknownTransactionCommitResultLabel)
            : new TimeoutException("server selection timed out");

        var result = await _bed.RunAsync("""
            { "operations": [ { "op": "insert", "schema": "Order", "input": { "Name": "a" } } ] }
            """);

        result.StatusCode.Should().Be(500);
        var body = Body(result);
        body.GetProperty("errorCode").GetString().Should().Be("TRANSACTION_OUTCOME_UNKNOWN");
        body.TryGetProperty("results", out _).Should().BeFalse();
        _bed.Tx.Sessions.CommitCalls.Should().Be(2);
        _bed.Tx.Queue.Items.Should().BeEmpty();
        BatchLog()["Outcome"].Should().Be("unknown");
    }

    [Fact]
    public async Task Example11_CommitOutcomeUnknown_500_NoResults_NothingEnqueued_OneLogError()
    {
        _bed.Tx.Sessions.CommitFault = _ => TransactionTestBed.CommandError(50, "MaxTimeMSExpired",
            MongoGatewayTransactions.UnknownTransactionCommitResultLabel);

        var result = await _bed.RunAsync("""
            { "operations": [
                { "op": "insert", "schema": "Order", "input": { "Name": "a" } },
                { "op": "insert", "schema": "Order", "input": { "Name": "b" } }
            ] }
            """);

        result.StatusCode.Should().Be(500);
        var body = Body(result);
        body.EnumerateObject().Select(p => p.Name).Should().Equal("success", "atomic", "errorCode", "message", "traceId");
        body.GetProperty("errorCode").GetString().Should().Be("TRANSACTION_OUTCOME_UNKNOWN");
        body.GetProperty("message").GetString().Should().Be("The batch's outcome is unknown; check the data before retrying.");
        _bed.Tx.Sessions.CommitCalls.Should().Be(4);
        _bed.Tx.Queue.Items.Should().BeEmpty();
        _bed.Logger.Errors.Should().ContainSingle();

        var entry = LogEntry();
        entry["ResponseStatus"].Should().Be("failed");
        entry["FailureKind"].Should().Be(GatewayFailureKind.Unhandled);
        entry["FailureCode"].Should().Be("TRANSACTION_OUTCOME_UNKNOWN");
        entry["DocumentCount"].Should().Be(0);
        BatchLog()["Outcome"].Should().Be("unknown");
        BatchLog()["Attempts"].Should().Be(1);
    }

    [Fact]
    public async Task C7_TransientErrorOnEveryCommit_409Conflict_AfterFourAttempts_NothingSaved()
    {
        _bed.Tx.Sessions.CommitFault = _ => TransactionTestBed.CommandError(112, "WriteConflict",
            MongoGatewayTransactions.TransientTransactionErrorLabel);

        var result = await _bed.RunAsync("""
            { "operations": [
                { "op": "insert", "schema": "Order", "input": { "Name": "a" } },
                { "op": "insert", "schema": "Order", "input": { "Name": "b" } }
            ] }
            """);

        result.StatusCode.Should().Be(409);
        var body = Body(result);
        body.GetProperty("errorCode").GetString().Should().Be("TRANSACTION_CONFLICT");
        body.TryGetProperty("failedOperation", out _).Should().BeFalse("the conflict came at commit, not in an operation");
        Statuses(body).Should().Equal("ROLLED_BACK", "ROLLED_BACK");
        _bed.Count("Orders").Should().Be(0);
        _bed.Tx.Queue.Items.Should().BeEmpty();
        BatchLog()["Attempts"].Should().Be(4);
        BatchLog()["Outcome"].Should().Be("rolled_back");
    }

    [Fact]
    public async Task C7_TransientOnce_ThenCommits_ResultsAndEventsFromTheCommittedAttemptOnly()
    {
        _bed.Tx.Sessions.CommitFault = call => call == 1
            ? TransactionTestBed.CommandError(112, "WriteConflict", MongoGatewayTransactions.TransientTransactionErrorLabel)
            : null;

        var result = await _bed.RunAsync("""{ "operations": [{ "op": "insert", "schema": "Order", "input": { "Name": "a" } }] }""");

        result.StatusCode.Should().Be(200, Body(result).GetRawText());
        _bed.Count("Orders").Should().Be(1);
        (await _bed.StoredAsync("Orders", Result(Body(result), 0).GetProperty("itemId").GetString()!)).Should().NotBeNull();
        _bed.Tx.Queue.Items.Should().ContainSingle();
        BatchLog()["Attempts"].Should().Be(2);
    }
}

/// <summary>A standalone server (C5): an all-or-nothing batch is 501 and writes nothing; the same batch each on its own saves.</summary>
[Collection("Mongo")]
public sealed class GatewayBatchStandaloneTests(MongoFixture fixture) : IDisposable
{
    private const string Batch = """
        { "atomic": ATOMIC, "operations": [
            { "op": "insert", "schema": "Order", "input": { "Name": "a" } },
            { "op": "insert", "schema": "Order", "input": { "Name": "b" } }
        ] }
        """;

    private readonly BatchBed _bed = new(fixture.CreateDatabase());

    public void Dispose() => ClearContext();

    [Fact]
    public async Task C5_Atomic_501_NothingWritten_NonAtomic_200()
    {
        var refused = await _bed.RunAsync(Batch.Replace("ATOMIC", "true"));

        refused.StatusCode.Should().Be(501);
        var body = Body(refused);
        body.GetProperty("errorCode").GetString().Should().Be("ATOMIC_NOT_SUPPORTED");
        body.GetProperty("message").GetString().Should().Be(
            "all-or-nothing needs a replica set; send atomic: false, or run your MongoDB as a replica set");
        body.TryGetProperty("results", out _).Should().BeFalse();
        _bed.Count("Orders").Should().Be(0);
        _bed.Tx.Queue.Items.Should().BeEmpty();

        var saved = await _bed.RunAsync(Batch.Replace("ATOMIC", "false"));

        saved.StatusCode.Should().Be(200, Body(saved).GetRawText());
        Statuses(Body(saved)).Should().Equal("OK", "OK");
        _bed.Count("Orders").Should().Be(2);
    }
}
