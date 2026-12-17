using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Gateway;

/// <summary>
/// Every record write cleans HTML down to safe markup and refuses script links before anything is written (pen-test
/// finding #171). GraphQL, REST, upsert and batch all reach these engine methods.
/// </summary>
public partial class MutationEngineTests
{
    private static EntityModel TodoApp() =>
        new(Schema(schemaName: "TodoApp", fields: new() { Field("ItemId"), Field("Title"), Field("Description") }), null);

    [Fact]
    public async Task Insert_WithSafeRichText_IsWrittenAsSent()
    {
        SetContext();
        SetBlocksCloud(false);
        BsonDocument? written = null;
        _repo.Setup(r => r.InsertAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()))
            .Callback<string, BsonDocument>((_, d) => written = d)
            .ReturnsAsync((string _, BsonDocument d) => d);
        var record = new Lazy<Dictionary<string, object?>>(() => new Dictionary<string, object?>
        {
            ["Title"] = "ticket",
            ["Description"] = "<p>Test Ticket</p>",
        });

        var result = await Engine().InsertAsync(TodoApp(), new InsertCommand("insertTodoApp", record));

        result.Acknowledged.Should().BeTrue();
        written!["Description"].AsString.Should().Be("<p>Test Ticket</p>");
    }

    [Fact]
    public async Task Insert_WithScript_IsWrittenCleaned()
    {
        SetContext();
        SetBlocksCloud(false);
        BsonDocument? written = null;
        _repo.Setup(r => r.InsertAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()))
            .Callback<string, BsonDocument>((_, d) => written = d)
            .ReturnsAsync((string _, BsonDocument d) => d);
        var record = new Lazy<Dictionary<string, object?>>(() => new Dictionary<string, object?>
        {
            ["Title"] = "pen test",
            ["Description"] = "<p>hi</p><script>alert(1)</script>",
        });

        await Engine().InsertAsync(TodoApp(), new InsertCommand("insertTodoApp", record));

        written!["Description"].AsString.Should().Be("<p>hi</p>");
    }

    [Fact]
    public async Task Insert_WithPlainTextHoldingLessThan_IsWritten()
    {
        SetContext();
        SetBlocksCloud(false);
        var record = new Lazy<Dictionary<string, object?>>(() => new Dictionary<string, object?>
        {
            ["Title"] = "maths",
            ["Description"] = "a < b and x <= 5",
        });

        var result = await Engine().InsertAsync(TodoApp(), new InsertCommand("insertTodoApp", record));

        result.Acknowledged.Should().BeTrue();
        _repo.Verify(r => r.InsertAsync(It.IsAny<string>(), It.Is<BsonDocument>(d => d["Description"] == "a < b and x <= 5")), Times.Once);
    }

    [Fact]
    public async Task Insert_WithScriptLink_IsRefusedAndNothingWritten()
    {
        SetContext();
        SetBlocksCloud(false);
        var record = new Lazy<Dictionary<string, object?>>(() => new Dictionary<string, object?>
        {
            ["Title"] = "javascript:alert(1)",
        });

        var act = () => Engine().InsertAsync(TodoApp(), new InsertCommand("insertTodoApp", record));

        var ex = (await act.Should().ThrowAsync<GatewayException>()).Which;
        ex.Code.Should().Be(GraphQlConstant.ValidationErrorErrorCode);
        ex.FieldErrors.Should().BeEquivalentTo(new[] { new GatewayFieldError("Title", MarkupGuard.ErrorMessage("Title"), MarkupGuard.ValidationType) });
        VerifyNothingWritten();
    }

    [Fact]
    public async Task Update_WithEventHandler_IsWrittenCleaned()
    {
        SetContext();
        SetBlocksCloud(false);
        _repo.Setup(r => r.GetItemAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>()))
            .ReturnsAsync(new BsonDocument { { "_id", "todo-1" }, { "Title", "old" } });
        BsonDocument? written = null;
        _repo.Setup(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>()))
            .Callback<string, BsonDocument, BsonDocument>((_, _, d) => written = d)
            .ReturnsAsync(new ActionResponse { Acknowledged = true, TotalImpactedData = 1 });
        var where = new WhereNode(new Dictionary<string, object?>
        {
            ["ItemId"] = new Dictionary<string, object?> { ["eq"] = "todo-1" },
        });
        var changes = new Lazy<Dictionary<string, object?>>(() => new Dictionary<string, object?>
        {
            ["Description"] = "<img src=x onerror=alert(1)>",
        });

        await Engine().UpdateAsync(TodoApp(), new UpdateCommand("updateTodoApp", where, changes));

        written!.ToString().Should().Contain("<img src=\\\"x\\\">").And.NotContain("onerror");
    }

    [Fact]
    public async Task InsertMany_CleansEveryRow()
    {
        SetContext();
        SetBlocksCloud(false);
        List<BsonDocument>? written = null;
        _repo.Setup(r => r.InsertManyAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()))
            .Callback<string, List<BsonDocument>>((_, d) => written = d)
            .ReturnsAsync(new BulkActionResponse { Acknowledged = true, TotalImpactedData = 2 });
        var records = new Lazy<List<Dictionary<string, object?>>>(() =>
        [
            new() { ["Title"] = "<p>fine</p>" },
            new() { ["Title"] = "<svg onload=alert(1)>x" },
        ]);

        await Engine().InsertManyAsync(TodoApp(), new InsertManyCommand("insertManyTodoApp", records));

        written!.Select(d => d["Title"].AsString).Should().Equal("<p>fine</p>", "");
    }
}
