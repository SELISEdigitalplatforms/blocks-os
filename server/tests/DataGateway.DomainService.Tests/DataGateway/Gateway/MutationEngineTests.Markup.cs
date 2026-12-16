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
/// Every record write refuses HTML markup and script links before anything is written (pen-test finding #171).
/// GraphQL, REST, upsert and batch all reach these engine methods.
/// </summary>
public partial class MutationEngineTests
{
    private const string MarkupPayload = "<script>alert(1)</script>";

    private static EntityModel TodoApp() =>
        new(Schema(schemaName: "TodoApp", fields: new() { Field("ItemId"), Field("Title"), Field("Description") }), null);

    private static GatewayFieldError MarkupError(string path) =>
        new(path, MarkupGuard.ErrorMessage(path), MarkupGuard.ValidationType);

    [Fact]
    public async Task Insert_WithMarkup_IsRefusedAndNothingWritten()
    {
        SetContext();
        SetBlocksCloud(false);
        var record = new Lazy<Dictionary<string, object?>>(() => new Dictionary<string, object?>
        {
            ["Title"] = "pen test",
            ["Description"] = MarkupPayload,
        });

        var act = () => Engine().InsertAsync(TodoApp(), new InsertCommand("insertTodoApp", record));

        var ex = (await act.Should().ThrowAsync<GatewayException>()).Which;
        ex.Code.Should().Be(GraphQlConstant.ValidationErrorErrorCode);
        ex.FieldErrors.Should().BeEquivalentTo(new[] { MarkupError("Description") });
        VerifyNothingWritten();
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
        _repo.Verify(r => r.InsertAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()), Times.Once);
    }

    [Fact]
    public async Task Update_WithMarkup_IsRefusedAndNothingWritten()
    {
        SetContext();
        SetBlocksCloud(false);
        _repo.Setup(r => r.GetItemAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>()))
            .ReturnsAsync(new BsonDocument { { "_id", "todo-1" }, { "Title", "old" } });
        var where = new WhereNode(new Dictionary<string, object?>
        {
            ["ItemId"] = new Dictionary<string, object?> { ["eq"] = "todo-1" },
        });
        var changes = new Lazy<Dictionary<string, object?>>(() => new Dictionary<string, object?>
        {
            ["Description"] = "<img src=x onerror=alert(1)>",
        });

        var act = () => Engine().UpdateAsync(TodoApp(), new UpdateCommand("updateTodoApp", where, changes));

        var ex = (await act.Should().ThrowAsync<GatewayException>()).Which;
        ex.Code.Should().Be(GraphQlConstant.ValidationErrorErrorCode);
        ex.FieldErrors.Should().BeEquivalentTo(new[] { MarkupError("Description") });
        VerifyNothingWritten();
    }

    [Fact]
    public async Task InsertMany_WithMarkupInOneRow_RefusesTheBatchAndNamesTheRow()
    {
        SetContext();
        SetBlocksCloud(false);
        var records = new Lazy<List<Dictionary<string, object?>>>(() =>
        [
            new() { ["Title"] = "fine" },
            new() { ["Title"] = "<svg onload=alert(1)>" },
        ]);

        var act = () => Engine().InsertManyAsync(TodoApp(), new InsertManyCommand("insertManyTodoApp", records));

        var ex = (await act.Should().ThrowAsync<GatewayException>()).Which;
        ex.Code.Should().Be(GraphQlConstant.ValidationErrorErrorCode);
        ex.ItemIndex.Should().Be(1);
        ex.FieldErrors.Should().BeEquivalentTo(new[] { MarkupError("Title") });
        _repo.Verify(r => r.InsertManyAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()), Times.Never);
    }
}
