using Blocks.Genesis.Entities.Data;
using Blocks.Genesis.DataAccess.Evaluation;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Gateway;

// #271: a field whose own Create/Edit level is Custom and that no column policy covers is refused for every caller
// but an impersonated one, with nothing written (M1-M6).
public partial class MutationEngineTests
{
    private const string ChangeOwnerRefused = "You don't have permission to change OwnerUserId on this record.";
    private const string SetOwnerRefused = "You don't have permission to set OwnerUserId on this record.";

    /// <summary><c>OwnerUserId</c> with its own Write and Edit levels Custom and no column policy; the schema itself is Public.</summary>
    private static SchemaDefinitionExtended OwnedSchema(FieldDefaultValue? ownerDefault = null)
    {
        var owner = Field("OwnerUserId", write: SchemaAccessLevel.Custom, edit: SchemaAccessLevel.Custom);
        owner.DefaultValue = ownerDefault;
        return Schema(fields: [Field("ItemId"), Field("Title"), owner]);
    }

    private static BsonDocument StoredP1(bool withOwner = true)
    {
        var stored = new BsonDocument { { "_id", "p1" }, { "ItemId", "p1" }, { "Title", "Alpha" } };
        if (withOwner)
            stored["OwnerUserId"] = "u1";
        return stored;
    }

    private static UpdateCommand UpdateP1(Dictionary<string, object?> changes) =>
        new("updatePerson", new WhereNode(new Dictionary<string, object?> { ["ItemId"] = new Dictionary<string, object?> { ["eq"] = "p1" } }),
            new Lazy<Dictionary<string, object?>>(() => changes));

    private void StoreAndAcceptUpdates(BsonDocument stored)
    {
        _repo.Setup(r => r.GetItemAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>())).ReturnsAsync(stored);
        _repo.Setup(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>()))
            .ReturnsAsync(new ActionResponse { Acknowledged = true, TotalImpactedData = 1 });
    }

    private static async Task<GatewayException> RefusedAsync(Func<Task> act) =>
        (await act.Should().ThrowAsync<GatewayException>()).Which;

    [Fact]
    public async Task Update_UncoveredOwnCustomField_Refused_NothingWrittenOrPublished_M1()
    {
        SetContext(userId: "u1");
        SetBlocksCloud(false);
        StoreAndAcceptUpdates(StoredP1());

        var ex = await RefusedAsync(() => Engine().UpdateAsync(new EntityModel(OwnedSchema(), null),
            UpdateP1(new() { ["OwnerUserId"] = "u2" })));

        ex.Code.Should().Be(GraphQlConstant.ValidationErrorErrorCode);
        ex.FieldErrors.Should().BeEquivalentTo([new GatewayFieldError("OwnerUserId", ChangeOwnerRefused, "ColumnAccess")]);
        VerifyNothingWritten();
        _publisher.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task InsertMany_OneItemSetsUncoveredOwnCustomField_WholeRequestRefused_M2()
    {
        SetContext(userId: "u1");
        SetBlocksCloud(false);
        var records = new Lazy<List<Dictionary<string, object?>>>(() =>
        [
            new() { ["Title"] = "Lamp" },
            new() { ["Title"] = "Desk", ["OwnerUserId"] = "u1" },
        ]);

        var ex = await RefusedAsync(() => Engine().InsertManyAsync(new EntityModel(OwnedSchema(), null), new InsertManyCommand("insertManyPerson", records)));

        ex.FieldErrors.Should().BeEquivalentTo([new GatewayFieldError("OwnerUserId", "Item 1: " + SetOwnerRefused, "ColumnAccess")]);
        _repo.Verify(r => r.InsertManyAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()), Times.Never);
        _publisher.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task Update_UncoveredOwnCustomField_Impersonated_Written_M3()
    {
        SetContext(userId: "u1", impersonated: true);
        SetBlocksCloud(false);
        StoreAndAcceptUpdates(StoredP1());

        var result = await Engine().UpdateAsync(new EntityModel(OwnedSchema(), null), UpdateP1(new() { ["OwnerUserId"] = "u2" }));

        result.Acknowledged.Should().BeTrue();
        _repo.Verify(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.Is<BsonDocument>(d => d["OwnerUserId"] == "u2")), Times.Once);
    }

    [Fact]
    public async Task EngineLevelNull_RefusedOnInsert_AndOverAStoredValue_AcceptedOverAMissingValue_M4()
    {
        SetContext(userId: "u1");
        SetBlocksCloud(false);
        var insert = new Lazy<Dictionary<string, object?>>(() => new() { ["Title"] = "Lamp", ["OwnerUserId"] = null });

        var onInsert = await RefusedAsync(() => Engine().InsertAsync(new EntityModel(OwnedSchema(), null), new InsertCommand("insertPerson", insert)));
        onInsert.FieldErrors.Should().BeEquivalentTo([new GatewayFieldError("OwnerUserId", SetOwnerRefused, "ColumnAccess")]);

        StoreAndAcceptUpdates(StoredP1());
        var overStored = await RefusedAsync(() => Engine().UpdateAsync(new EntityModel(OwnedSchema(), null),
            UpdateP1(new() { ["OwnerUserId"] = null, ["Title"] = "Alpha 2" })));
        overStored.FieldErrors.Should().BeEquivalentTo([new GatewayFieldError("OwnerUserId", ChangeOwnerRefused, "ColumnAccess")]);
        VerifyNothingWritten();

        StoreAndAcceptUpdates(StoredP1(withOwner: false));
        var overMissing = await Engine().UpdateAsync(new EntityModel(OwnedSchema(), null),
            UpdateP1(new() { ["OwnerUserId"] = null, ["Title"] = "Alpha 2" }));

        overMissing.Acknowledged.Should().BeTrue();
        _repo.Verify(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>()), Times.Once);
    }

    [Fact]
    public async Task Insert_ProtectedFieldLeftOut_FilledFromItsDefault_Accepted_M5()
    {
        SetContext(userId: "u1");
        SetBlocksCloud(false);
        var schema = OwnedSchema(new FieldDefaultValue { Kind = DefaultValueKind.Static, Value = "u-default" });
        var record = new Lazy<Dictionary<string, object?>>(() => new() { ["Title"] = "Lamp" });

        var result = await Engine().InsertAsync(new EntityModel(schema, null), new InsertCommand("insertPerson", record));

        result.Acknowledged.Should().BeTrue();
        _repo.Verify(r => r.InsertAsync(It.IsAny<string>(), It.Is<BsonDocument>(d => d["OwnerUserId"] == "u-default")), Times.Once);
    }

    [Fact]
    public async Task Update_UncoveredOwnCustomField_LogsOneWarningWithTheFieldNameAndNoValue_M6()
    {
        SetContext(userId: "u1");
        SetBlocksCloud(false);
        StoreAndAcceptUpdates(StoredP1());
        var logs = new RecordingLoggerProvider();
        var engine = new MongoGatewayDataEngine(_repo.Object, Resolver(), Principals(), logs.CreateLogger("MongoGatewayDataEngine"),
            eventPublisher: _publisher.Object);

        await RefusedAsync(() => engine.UpdateAsync(new EntityModel(OwnedSchema(), null), UpdateP1(new() { ["OwnerUserId"] = "value-not-logged" })));

        var warning = logs.Logs.Should().ContainSingle(l => l.Level == LogLevel.Warning).Which;
        warning.AllText().Should().Contain("OwnerUserId").And.Contain("Person").And.NotContain("value-not-logged");
    }

    [Fact]
    public async Task Insert_ValidationErrorAndUncoveredOwnCustomField_ValidationErrorComesFirst_C10()
    {
        SetContext(userId: "u1");
        SetBlocksCloud(false);
        var schema = OwnedSchema();
        schema.Fields.Single(f => f.Name == "Title").RequiredOn = RequiredOn.Insert;
        var record = new Lazy<Dictionary<string, object?>>(() => new() { ["OwnerUserId"] = "u1" });

        var ex = await RefusedAsync(() => Engine().InsertAsync(new EntityModel(schema, null), new InsertCommand("insertPerson", record)));

        ex.Message.Should().Be("Required fields are missing or empty.");
        ex.FieldErrors.Should().ContainSingle().Which.ValidationType.Should().Be("Required");
        VerifyNothingWritten();
    }
}
