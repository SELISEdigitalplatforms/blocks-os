using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Repositories;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Gateway;

/// <summary>
/// The legacy raw-JSON <c>filter</c> and <c>sort</c> may only name fields the entity declares. A stored field the
/// entity does not declare is never returned, so filtering, counting or sorting by it would reveal its value.
/// </summary>
[Collection("ContextSerial")]
public sealed class LegacyQueryGuardTests : IDisposable
{
    private const string FieldCode = "DATA_GATEWAY_FIELD_NOT_ALLOWED";

    private readonly Mock<IGqlDbRepository> _repo = new();

    public LegacyQueryGuardTests()
    {
        ClearContext();
        SetContext();
        _repo.Setup(r => r.GetItemsAsync(
                It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync([new BsonDocument { { "_id", "1" }, { "Name", "page" } }]);
    }

    public void Dispose()
    {
        ClearContext();
        GC.SuppressFinalize(this);
    }

    private static SchemaDefinitionExtended PersonSchema()
    {
        var address = Field("Address", "Address");
        address.Fields = [Field("City"), Field("Lines", isArray: true)];
        return Schema(read: SchemaAccessLevel.User, fields:
            [Field("ItemId"), Field("Name"), Field("Age", "Int"), Field("Roles", isArray: true), Field("Location", "GeoJson"), address]);
    }

    private Task Query(string? filter, string? sort = null) =>
        new MongoGatewayDataEngine(_repo.Object, Resolver(), Principals(), NullLogger.Instance).QueryAsync(
            new EntityModel(PersonSchema(), null),
            new QueryCommand("getPersons", null, null, 1, 10, ["Name"], LegacyFilterJson: filter, LegacySortJson: sort));

    private void VerifyNoRead() => _repo.Verify(r => r.GetItemsAsync(
        It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument>(),
        It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);

    [Theory]
    [InlineData("""{"Password": {"$regex": "^a"}}""")]
    [InlineData("""{"Password": "x"}""")]
    [InlineData("""{"name": {"$ne": null}}""")]
    [InlineData("""{"$or": [{"Name": "a"}, {"$nor": [{"Password": {"$gt": "m"}}]}]}""")]
    [InlineData("""{"Address.Secret": {"$exists": true}}""")]
    [InlineData("""{"Address": {"$elemMatch": {"Secret": {"$regex": "^a"}}}}""")]
    [InlineData("""{"Address": {"$not": {"$elemMatch": {"$or": [{"Secret": "a"}]}}}}""")]
    [InlineData("""{"Address": {"$all": [{"$elemMatch": {"Secret": "a"}}]}}""")]
    [InlineData("""{"Address.0.Secret": "a"}""")]
    public async Task Filter_OnAFieldTheEntityDoesNotDeclare_IsRefused_BeforeAnyRead(string filter)
    {
        var act = () => Query(filter);

        (await act.Should().ThrowAsync<GatewayException>()).Which.Code.Should().Be(FieldCode);
        VerifyNoRead();
    }

    [Theory]
    [InlineData("""{"$expr": {"$regexMatch": {"input": "$Password", "regex": "^a"}}}""", "$expr")]
    [InlineData("""{"$jsonSchema": {"properties": {"Password": {"pattern": "^a"}}}}""", "$jsonSchema")]
    [InlineData("""{"$text": {"$search": "a"}}""", "$text")]
    [InlineData("""{"$and": [{"$expr": {"$gt": ["$Password", "a"]}}]}""", "$expr")]
    [InlineData("""{"Name": {"$unknown": 1}}""", "$unknown")]
    [InlineData("""{"Address": {"$gt": {"City": "a", "Secret": "m"}}}""", "$gt")]
    public async Task Filter_WithAnOperatorThatReachesOtherFields_IsRefused_BeforeAnyRead(string filter, string named)
    {
        var act = () => Query(filter);

        var ex = (await act.Should().ThrowAsync<GatewayException>()).Which;
        ex.Code.Should().Be(MongoFilterGuard.ErrorCode);
        ex.Message.Should().Contain($"'{named}'");
        VerifyNoRead();
    }

    [Theory]
    [InlineData("""{"Name": "a"}""")]
    [InlineData("""{"ItemId": "1"}""")]
    [InlineData("""{"_id": {"$in": ["1", "2"]}}""")]
    [InlineData("""{"Name": {"$regex": "^p", "$options": "i"}}""")]
    [InlineData("""{"Age": {"$gte": 1, "$lt": 5}}""")]
    [InlineData("""{"CreatedDate": {"$gt": {"$date": "2026-01-01T00:00:00Z"}}, "IsDeleted": {"$ne": true}}""")]
    [InlineData("""{"$and": [{"OrganizationId": {"$ne": "default"}}, {"$or": [{"Name": {"$exists": true}}, {"Tags": {"$size": 0}}]}]}""")]
    [InlineData("""{"Roles": {"$elemMatch": {"$eq": "admin"}}}""")]
    [InlineData("""{"Roles": {"$not": {"$all": ["a", "b"]}}, "Roles.0": "a"}""")]
    [InlineData("""{"Address.City": "x", "Address.Lines.0": "y"}""")]
    [InlineData("""{"Address": {"$elemMatch": {"City": "x", "Lines": {"$in": ["a"]}}}}""")]
    [InlineData("""{"Address": {"City": "x"}}""")]
    [InlineData("""{"Location.coordinates": 1}""")]
    [InlineData("""{"Location": {"$near": {"$geometry": {"type": "Point", "coordinates": [1, 2]}, "$maxDistance": 5}}}""")]
    public async Task Filter_OnDeclaredFields_StillReads(string filter)
    {
        await FluentActions.Awaiting(() => Query(filter)).Should().NotThrowAsync();
    }

    [Theory]
    [InlineData("""{"Password": 1}""")]
    [InlineData("""{"Name": 1, "Address.Secret": -1}""")]
    [InlineData("""{"score": {"$meta": "textScore"}}""")]
    public async Task Sort_OnAFieldTheEntityDoesNotDeclare_IsRefused_BeforeAnyRead(string sort)
    {
        var act = () => Query(null, sort);

        (await act.Should().ThrowAsync<GatewayException>()).Which.Code.Should().Be(FieldCode);
        VerifyNoRead();
    }

    [Theory]
    [InlineData("""{"Name": 1, "CreatedDate": -1}""")]
    [InlineData("""{"Address.City": -1}""")]
    [InlineData("""{"_id": 1}""")]
    [InlineData("{}")]
    public async Task Sort_OnDeclaredFields_StillReads(string sort)
    {
        await FluentActions.Awaiting(() => Query(null, sort)).Should().NotThrowAsync();
    }

    /// <summary>MongoDB field names are case-sensitive: "name" is another stored field than the declared "Name".</summary>
    [Fact]
    public async Task TypedOrder_OnADeclaredNameInAnotherCase_IsRefused_BeforeAnyRead()
    {
        var engine = new MongoGatewayDataEngine(_repo.Object, Resolver(), Principals(), NullLogger.Instance);
        var act = () => engine.QueryAsync(new EntityModel(PersonSchema(), null), new QueryCommand(
            "getPersons", null, [new OrderItem("name", global::DataGateway.DomainService.Models.SortDirection.ASC)], 1, 10, ["Name"]));

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Contain("'name' is not defined");
        VerifyNoRead();
    }

    [Theory]
    [InlineData("""{"Password": {"$regex": "^a"}}""", FieldCode)]
    [InlineData("""{"$expr": {"$gt": ["$Password", "a"]}}""", MongoFilterGuard.ErrorCode)]
    public void MutationFilter_IsHeldToTheSameRules(string filter, string code)
    {
        var act = () => MutationFilterHelper.BuildBaseFilter(null, filter, isOwnerCheckRequested: false, PersonSchema());

        act.Should().Throw<GatewayException>().Which.Code.Should().Be(code);
    }
}
