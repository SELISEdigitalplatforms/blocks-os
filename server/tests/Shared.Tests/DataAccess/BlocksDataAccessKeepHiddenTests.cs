using System.Reflection;
using Blocks.DataAccess;
using Blocks.Genesis;
using Blocks.Genesis.DataAccess;
using Blocks.Genesis.DataAccess.Evaluation;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using Moq;
using Shared.Tests.Lmt;

namespace Shared.Tests.DataAccess;

/// <summary>
/// IBlocksDataAccess.KeepHiddenAsync: a partial update built from what a client sent back drops each $set of a
/// property a View column rule hides from the caller when it carries what the masked read showed, so saving what was
/// read never erases the stored value. Runs against a real (EphemeralMongo) collection holding the stored document.
/// </summary>
[Collection(MongoIntegrationCollection.Name)]
public class BlocksDataAccessKeepHiddenTests : IDisposable
{
    public sealed class Doc
    {
        [BsonId]
        public string Id { get; set; } = "d1";
        public string? Name { get; set; }
        public int Count { get; set; }
        public List<string> Variables { get; set; } = [];
    }

    private readonly Mock<IDataAccessResolver> _resolver = new();
    private readonly BlocksDataAccess _sut;
    private readonly IMongoCollection<Doc> _docs;
    private static readonly FilterDefinition<Doc> ById = Builders<Doc>.Filter.Eq(d => d.Id, "d1");

    public BlocksDataAccessKeepHiddenTests(MongoIntegrationFixture fixture)
    {
        BlocksContext.IsTestMode = true;
        SetContext("t1", authenticated: true);
        _sut = new BlocksDataAccess(_resolver.Object, NullLogger<BlocksDataAccess>.Instance);
        _docs = fixture.Collection<Doc>("keephidden_" + Guid.NewGuid().ToString("N"));
        _docs.InsertOne(new Doc { Name = "fn", Count = 3, Variables = ["A=1"] });
    }

    public void Dispose()
    {
        BlocksContext.SetContext(null);
        BlocksContext.IsTestMode = false;
    }

    private static void SetContext(string tenantId, bool authenticated) =>
        BlocksContext.SetContext(BlocksContext.Create(
            tenantId, new[] { "role" }, "user-1", authenticated, "uri", "org",
            DateTime.UtcNow.AddHours(1), "e@x.com", new[] { "perm" }, "octo",
            "phone", "display", "oauth", tenantId));

    /// <summary>ResolvedRead has an internal constructor (Genesis builds it); tests create it by reflection.</summary>
    private static ResolvedRead Resolved(Func<Dictionary<string, object>, Dictionary<string, object>> mask) =>
        (ResolvedRead)Activator.CreateInstance(typeof(ResolvedRead),
            BindingFlags.NonPublic | BindingFlags.Instance, null,
            new object?[] { new PolicyEvaluationResult { IsAccessGranted = true }, new BsonDocument(), null, mask }, null)!;

    private void ResolverHides(params string[] hidden) =>
        _resolver.Setup(r => r.ResolveReadAsync(LogicSchemas.FunctionEntity, It.IsAny<BsonDocument>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Resolved(row =>
            {
                foreach (var name in hidden) row[name] = null!;
                return row;
            }));

    private static BsonDocument Render(UpdateDefinition<Doc> update) =>
        (BsonDocument)update.Render(new RenderArgs<Doc>(BsonSerializer.LookupSerializer<Doc>(), BsonSerializer.SerializerRegistry));

    [Fact]
    public async Task WhatTheMaskedReadShowed_IsDropped_AndTheRestIsWritten()
    {
        ResolverHides("Variables", "Count");
        var update = Builders<Doc>.Update.Set(d => d.Name, "renamed").Set(d => d.Variables, []).Set(d => d.Count, 0);

        var kept = await _sut.KeepHiddenAsync(LogicSchemas.FunctionEntity, update, _docs, ById, "test");

        Render(kept!)["$set"].AsBsonDocument.Names.Should().BeEquivalentTo(["Name"]);
    }

    [Fact]
    public async Task AValueTheCallerSetThemselves_IsWritten()
    {
        ResolverHides("Variables", "Count");
        var update = Builders<Doc>.Update.Set(d => d.Variables, ["B=2"]).Set(d => d.Count, 9);

        var kept = await _sut.KeepHiddenAsync(LogicSchemas.FunctionEntity, update, _docs, ById, "test");

        kept.Should().BeSameAs(update);
    }

    [Fact]
    public async Task NothingLeftToWrite_ReturnsNull()
    {
        ResolverHides("Variables", "Count");
        var update = Builders<Doc>.Update.Set(d => d.Variables, []).Set(d => d.Count, 0);

        (await _sut.KeepHiddenAsync(LogicSchemas.FunctionEntity, update, _docs, ById, "test")).Should().BeNull();
    }

    [Fact]
    public async Task AMaskThatHidesNothing_LeavesTheUpdateAlone()
    {
        _resolver.Setup(r => r.ResolveReadAsync(LogicSchemas.FunctionEntity, It.IsAny<BsonDocument>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Resolved(row => row));
        var update = Builders<Doc>.Update.Set(d => d.Count, 0);

        (await _sut.KeepHiddenAsync(LogicSchemas.FunctionEntity, update, _docs, ById, "test")).Should().BeSameAs(update);
    }

    [Fact]
    public async Task AnUpdateWithoutSet_IsLeftAlone_WithoutAskingTheResolver()
    {
        var update = Builders<Doc>.Update.Inc(d => d.Count, 1);

        (await _sut.KeepHiddenAsync(LogicSchemas.FunctionEntity, update, _docs, ById, "test")).Should().BeSameAs(update);
        _resolver.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task NoUserContext_SkipsTheResolver()
    {
        BlocksContext.SetContext(null);
        var update = Builders<Doc>.Update.Set(d => d.Count, 0);

        (await _sut.KeepHiddenAsync(LogicSchemas.FunctionEntity, update, _docs, ById, "test")).Should().BeSameAs(update);
        _resolver.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AnotherTenantsDatabase_SkipsTheResolver()
    {
        var update = Builders<Doc>.Update.Set(d => d.Count, 0);

        (await _sut.KeepHiddenAsync(LogicSchemas.FunctionEntity, update, _docs, ById, "test", tenantId: "other")).Should().BeSameAs(update);
        _resolver.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task NoStoredDocument_LeavesTheUpdateAlone()
    {
        ResolverHides("Count");
        var update = Builders<Doc>.Update.Set(d => d.Count, 0);
        var missing = Builders<Doc>.Filter.Eq(d => d.Id, "nope");

        (await _sut.KeepHiddenAsync(LogicSchemas.FunctionEntity, update, _docs, missing, "test")).Should().BeSameAs(update);
    }
}
