using System.Diagnostics;
using System.Text.Json;
using Blocks.Genesis;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Api.Tests.Data.Infrastructure;
using BlocksTestContext = Api.Tests.Data.Infrastructure.BlocksTestContext;

namespace Api.Tests.Data;

/// <summary>
/// A REST batch's request-log entry carries <c>Batch</c> (mode, outcome, attempts, a line per operation; data gateway
/// batch spec §6.7), and Graph Log reads it into <c>batch</c>; every other entry reads exactly as before, with no
/// <c>batch</c> at all. The entry is stored the way the trace exporter stores the activity tag: each tag value through
/// <see cref="BsonValue.Create(object)"/>.
/// </summary>
[Collection("Mongo")]
public class GraphLogBatchTests
{
    private static readonly DateTime Day = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    private readonly GraphLogHistoryService _service;
    private readonly IMongoCollection<BsonDocument> _traces;

    public GraphLogBatchTests(MongoFixture fixture)
    {
        BlocksTestContext.Set();
        var db = fixture.CreateDatabase();
        _traces = db.GetCollection<BsonDocument>(TenantContext.GetTenantId());
        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(db);
        provider.Setup(p => p.GetDatabase(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>())).Returns(db);
        _service = new GraphLogHistoryService(provider.Object, new Mock<IBlocksSecret>().Object);
    }

    /// <summary>The activity tag <see cref="GatewayOperationActivity.Tag"/> writes, as a stored trace's GatewayOperation document.</summary>
    private void Store(string traceId, GatewayOperation operation, int minute)
    {
        using var activity = new Activity("tag").Start();
        GatewayOperationActivity.Tag(activity, operation);
        var tag = activity.TagObjects.Single(t => t.Key == "GatewayOperation").Value!;
        _traces.InsertOne(new BsonDocument
        {
            { "TraceId", traceId },
            { "Timestamp", Day.AddMinutes(minute) },
            { "Duration", 12.0 },
            { "Attributes", new BsonDocument("GatewayOperation", BsonValue.Create(tag)) },
        });
    }

    private static GatewayOperation BatchEntry() => new()
    {
        SchemaName = "batch",
        Transport = "rest",
        OperationType = "mutation",
        EntityName = string.Empty,
        ResponseStatus = "failed",
        FailureKind = GatewayFailureKind.BadRequest,
        FailureCode = "NOT_FOUND",
        InAppRequest = true,
        Batch = new GatewayBatchLog
        {
            Atomic = true,
            Outcome = GatewayBatchOutcome.RolledBack,
            Attempts = 1,
            Operations =
            [
                new GatewayBatchLogLine { Index = 0, Id = "a", Schema = "E", Op = "insert", Status = "ROLLED_BACK", RowsAffected = 0 },
                new GatewayBatchLogLine { Index = 1, Id = "u", Schema = "E", Op = "update", Status = "FAILED", RowsAffected = 0 },
                new GatewayBatchLogLine { Index = 2, Schema = "F", Op = "insert", Status = "NOT_RUN", RowsAffected = 0 },
            ],
        },
    };

    private static GatewayOperation SingleEntry() => new()
    {
        SchemaName = "insertE",
        Transport = "rest",
        EntityName = "E",
        OperationType = "mutation",
        ResponseStatus = "success",
        DocumentCount = 1,
        InAppRequest = true,
    };

    private static GetGraphLogHistoryRequest History() => new() { PageSize = 50, From = Day.Date, To = Day.Date };

    [Fact]
    public async Task BatchEntry_ReadsItsModeOutcomeAttemptsAndLines()
    {
        Store("b1", BatchEntry(), minute: 1);

        var item = (await _service.GetHistoryAsync(History())).Items.Single();

        item.SchemaName.Should().Be("batch");
        item.Batch.Should().NotBeNull();
        item.Batch!.Atomic.Should().BeTrue();
        item.Batch.Outcome.Should().Be("rolled_back");
        item.Batch.Attempts.Should().Be(1);
        item.Batch.Operations.Select(o => (o.Index, o.Id, o.Schema, o.Op, o.Status, o.RowsAffected)).Should().Equal(
            (0, "a", "E", "insert", "ROLLED_BACK", 0L),
            (1, "u", "E", "update", "FAILED", 0L),
            (2, (string?)null, "F", "insert", "NOT_RUN", 0L));
    }

    [Fact]
    public async Task BatchEntry_IsSerializedInCamelCase_TheNamesTheClientReads()
    {
        Store("b1", BatchEntry(), minute: 1);
        var item = (await _service.GetHistoryAsync(History())).Items.Single();

        var json = JsonSerializer.SerializeToElement(item, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        var batch = json.GetProperty("batch");
        batch.EnumerateObject().Select(p => p.Name).Should().Equal("atomic", "outcome", "attempts", "operations");
        batch.GetProperty("operations")[0].EnumerateObject().Select(p => p.Name)
            .Should().Equal("index", "id", "schema", "op", "status", "rowsAffected");
    }

    [Fact]
    public async Task OtherEntries_ReadAsBefore_WithoutABatch()
    {
        Store("s1", SingleEntry(), minute: 1);
        Store("b1", BatchEntry(), minute: 2);

        var items = (await _service.GetHistoryAsync(History())).Items;
        var single = items.Single(i => i.TraceId == "s1");

        single.Batch.Should().BeNull();
        single.SchemaName.Should().Be("insertE");
        single.EntityName.Should().Be("E");
        single.DocumentCount.Should().Be(1);
        JsonSerializer.SerializeToElement(single, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            .TryGetProperty("batch", out _).Should().BeFalse("an entry without batch data answers exactly as before");
    }

    [Fact]
    public void OnlyABatchEntry_CarriesTheBatchTag()
    {
        using var activity = new Activity("tag").Start();
        GatewayOperationActivity.Tag(activity, SingleEntry());

        var tag = (Dictionary<string, object?>)activity.TagObjects.Single(t => t.Key == "GatewayOperation").Value!;

        tag.Should().NotContainKey("Batch");
    }
}
