using System.Diagnostics;
using Blocks.Genesis;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.DataSources;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Schemas;
using DataGateway.DomainService.Services;
using DataGateway.Rest;
using DataGateway.Rest.Batch;
using DataGateway.Rest.Entities;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using StackExchange.Redis;
using DataGateway.DomainService.Tests.LockIn;
using DataGateway.DomainService.Tests.Infrastructure;
using static DataGateway.DomainService.Tests.Rest.BatchTestSupport;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Rest;

/// <summary>
/// The batch end to end below the controller over the real engine and policies, on the lock-in tenant in a throwaway
/// (standalone) Mongo database, with <see cref="FakeGatewayTransactions"/> in place of the store's transactions: what
/// each operation does to the data, its refs, and the result shapes of the examples (spec §7: 1, 3, 7, 10). A standalone
/// server cannot roll back, so an all-or-nothing batch here shows the answer, not the undone data; the replica-set
/// fixture shows that.
/// </summary>
[Collection("Mongo")]
public partial class GatewayBatchServiceTests : IDisposable
{
    private readonly MongoFixture _fixture;
    private readonly IMongoDatabase _db;
    private readonly GqlDbRepository _repository;
    private readonly Mock<IDataChangeEventPublisher> _publisher = new();
    private readonly Mock<IEntityModelProvider> _models = new();
    private readonly FakeGatewayTransactions _transactions = new();
    private readonly Activity _activity;

    public GatewayBatchServiceTests(MongoFixture fixture)
    {
        _fixture = fixture;
        _db = fixture.CreateDatabase();
        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetDatabase()).Returns(_db);
        provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(_db);
        provider.Setup(p => p.GetDatabase(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>())).Returns(_db);
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.GetHashValueAsync(It.IsAny<string>())).ReturnsAsync(Array.Empty<HashEntry>());
        var store = new Mock<IDataSourceConfigStore>();
        store.Setup(x => x.LoadAsync(It.IsAny<string>())).ReturnsAsync(new DataSourceRoute(false, "seed-secret", "default", "1"));
        _repository = new GqlDbRepository(provider.Object, cache.Object, Mock.Of<IDataSourceClientCache>(), store.Object);
        _activity = new Activity("batch-test").SetIdFormat(ActivityIdFormat.W3C).Start();
    }

    public void Dispose()
    {
        _activity.Dispose();
        try { _fixture.Client.DropDatabase(_db.DatabaseNamespace.DatabaseName); }
        catch { /* best effort */ }
        ClearContext();
        GC.SuppressFinalize(this);
    }

    private async Task<GatewayBatchService> ServiceAsync(LockInTenant? tenant = null)
    {
        tenant ??= LockInTenant.Standard;
        foreach (var (collection, rows) in tenant.Seed)
            await _db.GetCollection<BsonDocument>(collection).InsertManyAsync(rows);

        BlocksTestContext.Set(tenantId: BatchTestSupport.Tenant);
        var assembled = SchemaAssembler.Assemble(new SchemaSource
        {
            SchemaDefinitions = tenant.Schemas,
            DataValidations = tenant.Validations,
            DataAccessPolicies = tenant.Policies,
        });
        foreach (var entity in assembled.Where(s => s.SchemaType == SchemaType.Entity))
        {
            var others = assembled.Where(s => s.SchemaName != entity.SchemaName).ToDictionary(s => s.SchemaName);
            _models.Setup(m => m.GetAsync(BatchTestSupport.Tenant, entity.SchemaName)).ReturnsAsync(new EntityModel(entity, null, others));
        }

        var engine = new MongoGatewayDataEngine(_repository, Resolver(), Principals(), NullLogger.Instance, eventPublisher: _publisher.Object);
        var steps = new GatewayOperationSteps(_models.Object, Resolver(), Principals(), Options.Create(new RestLimits()), NullLogger<GatewayOperationSteps>.Instance);
        return new GatewayBatchService(engine, steps, _transactions, NullLogger<GatewayBatchService>.Instance);
    }

    private async Task<BsonDocument?> StoredAsync(string id) =>
        await _db.GetCollection<BsonDocument>("Products").Find(new BsonDocument("_id", id)).FirstOrDefaultAsync();

    private async Task<BsonDocument?> StoredByTitleAsync(string title) =>
        await _db.GetCollection<BsonDocument>("Products").Find(new BsonDocument("Title", title)).FirstOrDefaultAsync();

    [Fact]
    public async Task Example1_Atomic_InsertsWithRefs_AndAnUpdateByRef_200()
    {
        var service = await ServiceAsync();

        var result = await service.RunAsync(Request(roles: ["admin"]), Json("""
            { "operations": [
                { "id": "order", "op": "insert", "schema": "Product", "input": { "Title": "Order 42", "Stock": 1, "Owner": "u1" } },
                { "id": "lines", "op": "insert", "schema": "Product", "input": [
                    { "Title": "Line 0", "Owner": { "$ref": "order.itemId" } },
                    { "Title": "Line 1", "Owner": { "$ref": "order.itemId" } } ] },
                { "id": "customer", "op": "update", "schema": "Product",
                  "where": { "ItemId": { "eq": { "$ref": "order.itemId" } } }, "input": { "Stock": 7 } }
            ] }
            """));

        result.StatusCode.Should().Be(200, Body(result).GetRawText());
        var body = Body(result);
        Statuses(body).Should().Equal("OK", "OK", "OK");
        var orderId = Result(body, 0).GetProperty("itemId").GetString()!;
        Result(body, 0).GetProperty("totalImpactedData").GetInt64().Should().Be(1);
        var lineIds = Result(body, 1).GetProperty("itemIds").EnumerateArray().Select(i => i.GetString()!).ToList();
        lineIds.Should().HaveCount(2);
        Result(body, 1).GetProperty("totalImpactedData").GetInt64().Should().Be(2);
        Result(body, 2).GetProperty("totalImpactedData").GetInt64().Should().Be(1);
        Result(body, 2).GetProperty("id").GetString().Should().Be("customer");

        (await StoredAsync(lineIds[0]))!["Owner"].AsString.Should().Be(orderId);
        (await StoredAsync(lineIds[1]))!["Owner"].AsString.Should().Be(orderId);
        (await StoredAsync(orderId))!["Stock"].AsInt32.Should().Be(7);
        _transactions.AtomicRuns.Should().Be(1);
    }

    [Fact]
    public async Task Example7_Upsert_CreatesThenUpdates_ByRef()
    {
        var service = await ServiceAsync();

        var result = await service.RunAsync(Request(roles: ["admin"]), Json("""
            { "operations": [
                { "id": "a", "op": "upsert", "schema": "Product", "itemId": "e-1", "input": { "Title": "x" } },
                { "op": "upsert", "schema": "Product", "itemId": { "$ref": "a.itemId" }, "input": { "Title": "y" } }
            ] }
            """));

        result.StatusCode.Should().Be(200, Body(result).GetRawText());
        var body = Body(result);
        Result(body, 0).GetProperty("itemId").GetString().Should().Be("e-1");
        Result(body, 0).GetProperty("created").GetBoolean().Should().BeTrue();
        Result(body, 1).GetProperty("itemId").GetString().Should().Be("e-1");
        Result(body, 1).GetProperty("created").GetBoolean().Should().BeFalse();
        Result(body, 1).GetProperty("totalImpactedData").GetInt64().Should().Be(1);
        (await StoredAsync("e-1"))!["Title"].AsString.Should().Be("y");
    }

    [Fact]
    public async Task Example10_NonAtomic_ZeroMatchUpdate_207_TheOthersSaved()
    {
        var service = await ServiceAsync();

        var result = await service.RunAsync(Request(roles: ["admin"]), Json("""
            { "atomic": false, "operations": [
                { "id": "a", "op": "insert", "schema": "Product", "input": { "Title": "n1" } },
                { "id": "u", "op": "update", "schema": "Product", "where": { "Title": { "eq": "none" } }, "input": { "Stock": 1 } },
                { "op": "insert", "schema": "Product", "input": { "Title": "n2" } }
            ] }
            """));

        result.StatusCode.Should().Be(207);
        var body = Body(result);
        Statuses(body).Should().Equal("OK", "FAILED", "OK");
        Result(body, 1).GetProperty("httpStatus").GetInt32().Should().Be(404);
        Result(body, 1).GetProperty("errorCode").GetString().Should().Be("NOT_FOUND");
        Result(body, 1).GetProperty("message").GetString().Should().Be(
            "No data found to UPDATE or you don't have permission to UPDATE this record.");
        (await StoredByTitleAsync("n1")).Should().NotBeNull();
        (await StoredByTitleAsync("n2")).Should().NotBeNull();
    }

    [Fact]
    public async Task Example10_NonAtomic_StopOnError_LaterNotRun()
    {
        var service = await ServiceAsync();

        var result = await service.RunAsync(Request(roles: ["admin"]), Json("""
            { "atomic": false, "stopOnError": true, "operations": [
                { "op": "insert", "schema": "Product", "input": { "Title": "n1" } },
                { "op": "delete", "schema": "Product", "where": { "Title": { "eq": "none" } } },
                { "op": "insert", "schema": "Product", "input": { "Title": "n2" } }
            ] }
            """));

        result.StatusCode.Should().Be(207);
        Statuses(Body(result)).Should().Equal("OK", "FAILED", "NOT_RUN");
        (await StoredByTitleAsync("n2")).Should().BeNull();
    }

    [Fact]
    public async Task Example10_Atomic_ZeroMatch_404_NamingTheUpdate()
    {
        var service = await ServiceAsync();

        var result = await service.RunAsync(Request(roles: ["admin"]), Json("""
            { "operations": [
                { "id": "a", "op": "insert", "schema": "Product", "input": { "Title": "n1" } },
                { "id": "u", "op": "update", "schema": "Product", "where": { "Title": { "eq": "none" } }, "input": { "Stock": 1 } },
                { "op": "insert", "schema": "Product", "input": { "Title": "n2" } }
            ] }
            """));

        result.StatusCode.Should().Be(404);
        var body = Body(result);
        body.GetProperty("message").GetString().Should().Be("No data found to UPDATE or you don't have permission to UPDATE this record.");
        body.GetProperty("failedOperation").GetRawText().Should().Be("""{"index":1,"id":"u"}""");
        Statuses(body).Should().Equal("ROLLED_BACK", "FAILED", "NOT_RUN");
    }

    [Fact]
    public async Task ZeroMatch_RowsHiddenByTheReadRule_404()
    {
        // p1 (Alpha) belongs to u1: u2 may not see it, so for u2 the delete matches nothing.
        var service = await ServiceAsync();

        var result = await service.RunAsync(Request(user: "u2"), Json("""
            { "atomic": false, "operations": [{ "op": "delete", "schema": "Product", "where": { "Title": { "eq": "Alpha" } }, "hardDelete": true }] }
            """));

        result.StatusCode.Should().Be(207);
        Result(Body(result), 0).GetProperty("httpStatus").GetInt32().Should().Be(404);
        (await StoredAsync("p1")).Should().NotBeNull();
    }

    [Fact]
    public async Task Example3_NonAtomic_FailedTarget_DependencyFailed_OthersSaved()
    {
        var service = await ServiceAsync();

        var result = await service.RunAsync(Request(roles: ["admin"]), Json("""
            { "atomic": false, "operations": [
                { "id": "x", "op": "insert", "schema": "Product", "input": { "ItemId": "bad id!", "Title": "x" } },
                { "op": "insert", "schema": "Product", "input": { "Title": "ref", "Owner": { "$ref": "x.itemId" } } },
                { "op": "insert", "schema": "Product", "input": { "Title": "ok" } }
            ] }
            """));

        result.StatusCode.Should().Be(207);
        var body = Body(result);
        Statuses(body).Should().Equal("FAILED", "DEPENDENCY_FAILED", "OK");
        Result(body, 0).GetProperty("httpStatus").GetInt32().Should().Be(400);
        Result(body, 1).GetProperty("httpStatus").GetInt32().Should().Be(424);
        (await StoredByTitleAsync("ref")).Should().BeNull();
        (await StoredByTitleAsync("ok")).Should().NotBeNull();
    }

    [Fact]
    public async Task Atomic_DuplicateUniqueValue_409_AsTheSingleRoute()
    {
        var service = await ServiceAsync();

        var result = await service.RunAsync(Request(roles: ["admin"]), Json("""
            { "operations": [
                { "op": "insert", "schema": "Product", "input": { "Title": "Fresh" } },
                { "op": "insert", "schema": "Product", "input": { "Title": "Alpha" } }
            ] }
            """));

        result.StatusCode.Should().Be(409);
        var body = Body(result);
        body.GetProperty("errorCode").GetString().Should().Be("VALIDATION_ERROR");
        body.GetProperty("fieldErrors")[0].GetProperty("validationType").GetString().Should().Be("Unique");
        Statuses(body).Should().Equal("ROLLED_BACK", "FAILED");
    }

    [Fact]
    public async Task OneOperationBatch_WritesAsItsSingleRoute()
    {
        var service = await ServiceAsync();

        var result = await service.RunAsync(Request(roles: ["admin"]), Json("""
            { "atomic": false, "operations": [{ "op": "insert", "schema": "Product", "input": { "ItemId": "solo-1", "Title": "Solo", "Stock": 3 } }] }
            """));

        result.StatusCode.Should().Be(200);
        Result(Body(result), 0).GetProperty("itemId").GetString().Should().Be("solo-1");
        var stored = (await StoredAsync("solo-1"))!;
        stored["Title"].AsString.Should().Be("Solo");
        stored["Stock"].AsInt32.Should().Be(3);
        _publisher.Invocations.Should().NotBeEmpty("the insert's event is published as the single route publishes it");
    }
}
