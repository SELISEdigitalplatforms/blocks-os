using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Repositories;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Gateway;

/// <summary>
/// The legacy raw-JSON <c>filter</c> must not make MongoDB run JavaScript: an anonymous caller with only the public
/// x-blocks-key could otherwise send <c>{"$where": "for(;;){}"}</c> on a public entity and hold the database CPU.
/// Ordinary operators stay allowed; the row-level access filter is ANDed on top of them.
/// </summary>
[Collection("ContextSerial")]
public sealed class MongoFilterGuardTests : IDisposable
{
    private readonly Mock<IGqlDbRepository> _repo = new();

    public void Dispose()
    {
        ClearContext();
        GC.SuppressFinalize(this);
    }

    [Theory]
    [InlineData("""{"$where": "var s=0; for(var i=0;i<100000000;i++){s+=i;} return true"}""", "$where")]
    [InlineData("""{"$where": "true"}""", "$where")]
    [InlineData("""{"$and": [{"Name": "a"}, {"$where": "true"}]}""", "$where")]
    [InlineData("""{"$or": [{"Name": "a"}, {"$nor": [{"$where": "true"}]}]}""", "$where")]
    [InlineData("""{"$expr": {"$function": {"body": "function(){return true}", "args": [], "lang": "js"}}}""", "$function")]
    [InlineData("""{"$expr": {"$eq": [{"$accumulator": {}}, 1]}}""", "$accumulator")]
    [InlineData("""{"Name": {"$code": "function(){return true}"}}""", "a JavaScript value")]
    public void JavaScript_IsRefused_AtAnyDepth(string json, string named)
    {
        var act = () => MongoFilterGuard.EnsureSafe(BsonSerializer.Deserialize<BsonDocument>(json));

        var ex = act.Should().Throw<GatewayException>().Which;
        ex.Code.Should().Be(MongoFilterGuard.ErrorCode);
        ex.Message.Should().Contain($"'{named}'");
    }

    [Theory]
    [InlineData("""{"Name": "page"}""")]
    [InlineData("""{"Name": {"$regex": "^p"}}""")]
    [InlineData("""{"Name": {"$ne": "zzz"}}""")]
    [InlineData("""{"$or": [{"Name": "a"}, {"Name": "b"}]}""")]
    [InlineData("""{"$expr": {"$eq": ["$Name", "page"]}}""")]
    [InlineData("""{"Name": "$where"}""")]
    [InlineData("""{"Tags": {"$in": ["$function", "x"]}}""")]
    public void OrdinaryFilters_AreAllowed(string json)
    {
        var doc = BsonSerializer.Deserialize<BsonDocument>(json);

        MongoFilterGuard.EnsureSafe(doc).Should().BeSameAs(doc);
    }

    [Fact]
    public void AbsurdNesting_IsRefused()
    {
        BsonValue nested = new BsonDocument("Name", "a");
        for (var i = 0; i < 150; i++) nested = new BsonDocument("$and", new BsonArray { nested });

        var act = () => MongoFilterGuard.EnsureSafe((BsonDocument)nested);

        act.Should().Throw<GatewayException>().Which.Code.Should().Be(MongoFilterGuard.ErrorCode);
    }

    [Fact]
    public async Task Read_WithWhere_IsRefused_BeforeAnyDatabaseCall()
    {
        ClearContext();
        SetBlocksCloud(true);
        var schema = Schema(read: SchemaAccessLevel.Public, fields: new() { Field("Name") });
        var engine = new MongoGatewayDataEngine(_repo.Object, Resolver(), Principals(), NullLogger.Instance);
        var command = new QueryCommand("getPersons", null, null, 1, 1, ["Name"],
            LegacyFilterJson: """{"$where": "var s=0; for(var i=0;i<100000000;i++){s+=i;} return true"}""");

        var act = () => engine.QueryAsync(new EntityModel(schema, null), command);

        (await act.Should().ThrowAsync<GatewayException>()).Which.Code.Should().Be(MongoFilterGuard.ErrorCode);
        _repo.Verify(r => r.GetItemsAsync(
            It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument>(),
            It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task Read_WithAnOrdinaryOperator_StillReads()
    {
        ClearContext();
        SetBlocksCloud(true);
        var schema = Schema(read: SchemaAccessLevel.Public, fields: new() { Field("Name") });
        _repo.Setup(r => r.GetItemsAsync(
                It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync([new BsonDocument { { "_id", "1" }, { "Name", "page" } }]);
        var engine = new MongoGatewayDataEngine(_repo.Object, Resolver(), Principals(), NullLogger.Instance);
        var command = new QueryCommand("getPersons", null, null, 1, 1, ["Name"],
            LegacyFilterJson: """{"Name": {"$regex": "^p"}}""");

        var result = await engine.QueryAsync(new EntityModel(schema, null), command);

        result.Items.Should().ContainSingle();
    }

    [Fact]
    public void MutationFilter_WithWhere_IsRefused()
    {
        var schema = Schema(fields: new() { Field("Name") });

        var act = () => MutationFilterHelper.BuildBaseFilter(null, """{"$where": "true"}""", isOwnerCheckRequested: false, schema);

        act.Should().Throw<GatewayException>().Which.Code.Should().Be(MongoFilterGuard.ErrorCode);
    }
}
