using System.Diagnostics;
using Blocks.Genesis.Entities.Data;
using Blocks.Genesis.DataAccess.Evaluation;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Notifications;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Gateway;

/// <summary>
/// The mutation half of the gateway engine, called without GraphQL. The input is lazy: the engine reads it
/// only where the GraphQL path parsed it, so an access refusal or a no-match comes before an invalid input.
/// </summary>
[Collection("ContextSerial")]
public partial class MutationEngineTests : IDisposable
{
    // The resolver's refusal message, which PrepareMutation passes through as it always has.
    private const string ForbiddenWriteMessage = "No policy grants access to this resource.";
    private const string GeoJsonMessage = "Invalid GeoJson value for field 'Location': coordinates are missing";

    private readonly Mock<IGqlDbRepository> _repo = new();
    private readonly Mock<IDataChangeEventPublisher> _publisher = new();

    public void Dispose()
    {
        ClearContext();
        GC.SuppressFinalize(this);
    }

    private MongoGatewayDataEngine Engine() =>
        new(_repo.Object, Resolver(), Principals(), NullLogger.Instance, eventPublisher: _publisher.Object);

    /// <summary>A record that fails to build the way an invalid GeoJson literal does, and remembers being read.</summary>
    private sealed class ThrowingInput<T>
    {
        public ThrowingInput() =>
            Lazy = new Lazy<T>(() =>
            {
                Evaluated = true;
                throw new InvalidCastException(GeoJsonMessage);
            });

        public bool Evaluated { get; private set; }

        public Lazy<T> Lazy { get; }
    }

    private void VerifyNothingWritten()
    {
        _repo.Verify(r => r.InsertAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()), Times.Never);
        _repo.Verify(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>()), Times.Never);
    }

    [Fact]
    public async Task Insert_AnonymousWithInvalidGeoJson_FailsOnAccessNotGeoJson()
    {
        // An anonymous caller on a Custom entity with no policy that allows the write: PrepareMutation refuses it.
        // (A User-level entity is refused for an anonymous caller by the schema-access middleware, before
        // MutationService runs; that is the AUTH_NOT_AUTHENTICATED of the insert-anonymous golden. The policy
        // check in the engine grants non-Custom levels, so the refusal tested here is the engine's own.)
        SetContext(userId: string.Empty, userName: string.Empty, isAuthenticated: false);
        SetBlocksCloud(false);
        using var activity = new Activity("request").Start();
        var schema = Schema(write: SchemaAccessLevel.Custom, fields: new() { Field("Title"), Field("Location", "GeoJson") });
        var input = new ThrowingInput<Dictionary<string, object?>>();

        var act = () => Engine().InsertAsync(new EntityModel(schema, null), new InsertCommand("insertPerson", input.Lazy));

        var ex = (await act.Should().ThrowAsync<GatewayException>()).Which;
        // PrepareMutation's refusal: the code and message MutationService threw before the move.
        ex.Code.Should().Be(GraphQlConstant.ForbiddenErrorCode);
        ex.Message.Should().Be(ForbiddenWriteMessage);
        ex.FieldErrors.Should().BeNull();
        input.Evaluated.Should().BeFalse();
        GatewayOperationActivity.GetOrCreate(activity).FailureKind.Should().Be(GatewayFailureKind.Authorization);
        GatewayOperationActivity.GetOrCreate(activity).FailureCode.Should().Be(GraphQlConstant.ForbiddenErrorCode);
        VerifyNothingWritten();
    }

    [Fact]
    public async Task Update_NoMatchWithInvalidGeoJson_ReturnsNotFound()
    {
        SetContext();
        SetBlocksCloud(false);
        _repo.Setup(r => r.GetItemAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>()))
            .ReturnsAsync((BsonDocument?)null);
        var schema = Schema(fields: new() { Field("Title"), Field("Location", "GeoJson") });
        var where = new WhereNode(new Dictionary<string, object?>
        {
            ["Title"] = new Dictionary<string, object?> { ["eq"] = "nothing has this" }
        });
        var changes = new ThrowingInput<Dictionary<string, object?>>();

        var result = await Engine().UpdateAsync(
            new EntityModel(schema, null), new UpdateCommand("updatePerson", where, changes.Lazy));

        result.Acknowledged.Should().BeFalse();
        result.Message.Should().Be("No data found to UPDATE or you don't have permission to UPDATE this record.");
        changes.Evaluated.Should().BeFalse();
        VerifyNothingWritten();
    }

    [Fact]
    public async Task UpdateMany_NoMatchWithInvalidGeoJson_ReturnsNotFound()
    {
        SetContext();
        SetBlocksCloud(false);
        _repo.Setup(r => r.GetItemsAsync(
                It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument?>(),
                It.IsAny<BsonDocument?>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new List<BsonDocument>());
        var schema = Schema(fields: new() { Field("Title"), Field("Location", "GeoJson") });
        var changes = new ThrowingInput<Dictionary<string, object?>>();

        var result = await Engine().UpdateManyAsync(
            new EntityModel(schema, null), new UpdateManyCommand("updateManyPerson", null, changes.Lazy, "{}"));

        result.Acknowledged.Should().BeFalse();
        changes.Evaluated.Should().BeFalse();
    }

    [Fact]
    public async Task Validation_ThrowsGatewayExceptionWithFieldErrors()
    {
        SetContext();
        SetBlocksCloud(false);
        using var activity = new Activity("request").Start();
        var name = new FieldDefinitionResponse { Name = "Name", Type = "String", RequiredOn = RequiredOn.Insert };
        var schema = Schema(fields: new() { name, Field("Age", "Int") });
        var record = new Lazy<Dictionary<string, object?>>(() => new Dictionary<string, object?> { ["Age"] = 3 });

        var act = () => Engine().InsertAsync(new EntityModel(schema, null), new InsertCommand("insertPerson", record));

        var ex = (await act.Should().ThrowAsync<GatewayException>()).Which;
        ex.Code.Should().Be(GraphQlConstant.ValidationErrorErrorCode);
        ex.Message.Should().Be("Required fields are missing or empty.");
        ex.FieldErrors.Should().BeEquivalentTo(new[]
        {
            new GatewayFieldError("Name", "Field 'Name' is required for insert.", "Required")
        });
        GatewayOperationActivity.GetOrCreate(activity).FailureKind.Should().Be(GatewayFailureKind.Validation);
        VerifyNothingWritten();
    }

    [Fact]
    public async Task Insert_WithoutEventPublisher_ThrowsBeforeWriting()
    {
        SetContext();
        SetBlocksCloud(false);
        var engine = new MongoGatewayDataEngine(_repo.Object, Resolver(), Principals(), NullLogger.Instance);
        var record = new Lazy<Dictionary<string, object?>>(() => new Dictionary<string, object?> { ["Name"] = "Ann" });

        var act = () => engine.InsertAsync(new EntityModel(Schema(fields: new() { Field("Name") }), null), new InsertCommand("insertPerson", record));

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("MongoGatewayDataEngine was created without an event publisher");
        VerifyNothingWritten();
    }

    // ---- column rules on a mutation's where (spec #311) and legacy filter (spec #270) ----

    private const string FilterRefusal =
        "Argument 'filter' cannot be used on this entity: a column access rule protects some of its fields. Use 'where' and 'order' instead.";

    /// <summary>Product, open to signed-in writers, with <c>Secret</c> (own Custom read level) readable by admins only.</summary>
    private static EntityModel Product() =>
        new(Schema(
            schemaName: "Product",
            collectionName: "Products",
            fields: new() { Field("ItemId"), Field("Title"), Field("Secret", read: SchemaAccessLevel.Custom) },
            policies: new()
            {
                Policy(PolicyType.CLS, PolicyOperation.READ, ["Secret"],
                    Group(PolicyLogicalOperator.AND, Rule(ConditionSource.AUTH, "roles", PolicyOperator.CONTAIN, staticValue: "admin")),
                    priority: 1, name: "secret-read"),
            }),
            null);

    private static Lazy<Dictionary<string, object?>> Changes() => new(() => new Dictionary<string, object?> { ["Title"] = "x" });

    /// <summary>The four filtered writes with the same where and legacy filter.</summary>
    private static IEnumerable<(string Name, Func<MongoGatewayDataEngine, Task> Run)> FilteredWrites(WhereNode? where, string? legacyFilter)
    {
        var entity = Product();
        yield return ("update", e => e.UpdateAsync(entity, new UpdateCommand("updateProduct", where, Changes(), legacyFilter)));
        yield return ("delete", e => e.DeleteAsync(entity, new DeleteCommand("deleteProduct", where, HardDelete: false, legacyFilter)));
        yield return ("updateMany", e => e.UpdateManyAsync(entity, new UpdateManyCommand("updateManyProduct", where, Changes(), legacyFilter)));
        yield return ("deleteMany", e => e.DeleteManyAsync(entity, new DeleteManyCommand("deleteManyProduct", where, HardDelete: false, legacyFilter)));
    }

    private async Task ShouldRefuseEveryWrite(WhereNode? where, string? legacyFilter, string expectedMessage)
    {
        var notifier = new Mock<IMutationNotifier>(MockBehavior.Strict);
        var engine = new MongoGatewayDataEngine(
            _repo.Object, Resolver(), Principals(), NullLogger.Instance, eventPublisher: _publisher.Object, notifier: notifier.Object);
        foreach (var (name, run) in FilteredWrites(where, legacyFilter))
        {
            using var activity = new Activity("request").Start();

            var ex = (await FluentActions.Awaiting(() => run(engine)).Should().ThrowAsync<GatewayException>()).Which;

            ex.Code.Should().Be(GraphQlConstant.ForbiddenErrorCode, name);
            ex.Message.Should().Be(expectedMessage, name);
            var operation = GatewayOperationActivity.GetOrCreate(activity);
            operation.FailureKind.Should().Be(GatewayFailureKind.Authorization, name);
            operation.MongoQuery.Should().BeEmpty(name);
        }

        // No read, write, archive row, change event or notification.
        _repo.VerifyNoOtherCalls();
        _publisher.VerifyNoOtherCalls();
        notifier.VerifyNoOtherCalls();
    }

    /// <summary>
    /// Runs the four filtered writes with no stored row matching, and returns the Mongo filter each logged. Every write
    /// answers not found and nothing is written, published or notified.
    /// </summary>
    private static BsonDocument Render(FilterDefinition<BsonDocument> filter) =>
        filter.Render(new RenderArgs<BsonDocument>(MongoDB.Bson.Serialization.BsonSerializer.SerializerRegistry.GetSerializer<BsonDocument>(),
            MongoDB.Bson.Serialization.BsonSerializer.SerializerRegistry));

    private async Task<List<string>> FiltersOfEveryWrite(WhereNode where)
    {
        // Every write first reads the rows its filter selects; none is found, so nothing is written. The filter each
        // write reads with is the one it would write with.
        var read = new List<string>();
        _repo.Setup(r => r.GetItemAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>()))
            .Callback((string _, FilterDefinition<BsonDocument> f) => read.Add(Render(f).ToString()))
            .ReturnsAsync((BsonDocument?)null);
        _repo.Setup(r => r.GetItemsAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument?>(),
                It.IsAny<BsonDocument?>(), It.IsAny<int>(), It.IsAny<int>()))
            .Callback((string _, FilterDefinition<BsonDocument> f, BsonDocument? _, BsonDocument? _, int _, int _) => read.Add(Render(f).ToString()))
            .ReturnsAsync([]);
        _repo.Setup(r => r.GetItemsBatchAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>(),
                It.IsAny<int>(), It.IsAny<long>()))
            .Callback((string _, BsonDocument f, BsonDocument _, int _, long _) => read.Add(f.ToString()))
            .ReturnsAsync(new DocumentBatch());
        var notifier = new Mock<IMutationNotifier>(MockBehavior.Strict);
        var engine = new MongoGatewayDataEngine(
            _repo.Object, Resolver(), Principals(), NullLogger.Instance, eventPublisher: _publisher.Object, notifier: notifier.Object);

        var filters = new List<string>();
        foreach (var (name, run) in FilteredWrites(where, legacyFilter: null))
        {
            read.Clear();

            await run(engine);

            read.Should().NotBeEmpty(name);
            filters.Add(string.Join(" ", read));
        }

        _repo.Verify(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<BsonDocument>(), It.IsAny<BsonDocument>()), Times.Never);
        _repo.Verify(r => r.DeleteAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()), Times.Never);
        _repo.Verify(r => r.DeleteManyAsync(It.IsAny<string>(), It.IsAny<BsonDocument>()), Times.Never);
        _publisher.VerifyNoOtherCalls();
        notifier.VerifyNoOtherCalls();
        return filters;
    }

    /// <summary>
    /// E4 (spec #311 H9, C3, 309-D6): a where on a protected field no longer refuses update, delete, updateMany and
    /// deleteMany. A caller who may not read Secret filters on null: the condition becomes a constant and the stored
    /// value never reaches the filter. The admin (token-only rule: the fast path) filters on the stored value as written.
    /// </summary>
    [Theory]
    [InlineData("user")]
    [InlineData("admin")]
    public async Task WhereOnProtectedField_EveryFilteredWriteFiltersOnTheValueTheCallerSees(string role)
    {
        SetContext(roles: [role]);
        SetBlocksCloud(false);
        var where = new WhereNode(new Dictionary<string, object?>
        {
            ["or"] = new List<object?>
            {
                new Dictionary<string, object?> { ["ItemId"] = new Dictionary<string, object?> { ["eq"] = "p1" } },
                new Dictionary<string, object?> { ["Secret"] = new Dictionary<string, object?> { ["startsWith"] = "s-" } },
            },
        });

        var filters = await FiltersOfEveryWrite(where);

        filters.Should().HaveCount(4);
        if (role == "admin")
            filters.Should().OnlyContain(f => f.Contains("\"Secret\" : { \"$regex\"") && f.Contains("\"pattern\" : \"^s-\"") && !f.Contains("$exists"));
        else
            filters.Should().OnlyContain(f => !f.Contains("Secret") && f.Contains("\"$exists\" : false"));
    }

    /// <summary>E5 (C6, C9): a legacy filter other than by id is refused, also next to a valid typed where.</summary>
    [Theory]
    [InlineData("""{"Secret":"s-one"}""", false)]
    [InlineData("""{"ItemId":{"$eq":"p1"}}""", false)]
    [InlineData("{ItemId:'p1'}", false)]
    [InlineData("""{"Title":"a"}""", true)]
    public async Task LegacyFilter_OnAProtectingEntity_RefusesEveryFilteredWrite(string filter, bool withTypedWhere)
    {
        SetContext();
        SetBlocksCloud(false);
        var where = withTypedWhere
            ? new WhereNode(new Dictionary<string, object?> { ["ItemId"] = new Dictionary<string, object?> { ["eq"] = "p1" } })
            : null;

        await ShouldRefuseEveryWrite(where, filter, FilterRefusal);
    }

    /// <summary>H7, H8: the by-id legacy filter and a not-supplied one reach the repository as before.</summary>
    [Theory]
    [InlineData("""{"ItemId":"p1"}""")]
    [InlineData("""{"_id":"p1"}""")]
    [InlineData("{}")]
    [InlineData(" {} ")]
    [InlineData("  ")]
    [InlineData("")]
    [InlineData(null)]
    public async Task LegacyByIdOrNotSupplied_ReachesTheRepository(string? filter)
    {
        SetContext();
        SetBlocksCloud(false);
        _repo.Setup(r => r.GetItemAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>()))
            .ReturnsAsync((BsonDocument?)null);

        var result = await Engine().UpdateAsync(Product(), new UpdateCommand("updateProduct", null, Changes(), filter));

        result.Acknowledged.Should().BeFalse();
        _repo.Verify(r => r.GetItemAsync("Products", It.IsAny<FilterDefinition<BsonDocument>>()), Times.Once);
    }

    /// <summary>E6 (C10): a caller the row rules refuse gets the row-rule refusal, not the column guard's.</summary>
    [Fact]
    public async Task RowRuleRefusal_KeepsPriority()
    {
        SetContext();
        SetBlocksCloud(false);
        var entity = Product();
        entity.Schema.EditAccessLevel = SchemaAccessLevel.Custom;
        var where = new WhereNode(new Dictionary<string, object?> { ["Secret"] = new Dictionary<string, object?> { ["eq"] = "s-one" } });

        var act = () => Engine().UpdateManyAsync(entity, new UpdateManyCommand("updateManyProduct", where, Changes()));

        var ex = (await act.Should().ThrowAsync<GatewayException>()).Which;
        ex.Code.Should().Be(GraphQlConstant.ForbiddenErrorCode);
        ex.Message.Should().Be(ForbiddenWriteMessage);
        _repo.VerifyNoOtherCalls();
    }

    /// <summary>E7 (H6): the root tenant may still write by a where on the protected field.</summary>
    [Fact]
    public async Task RootTenant_WhereOnProtectedField_ReachesTheRepository()
    {
        SetContext(impersonated: true);
        SetBlocksCloud(false);
        _repo.Setup(r => r.GetItemsAsync(
                It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument?>(),
                It.IsAny<BsonDocument?>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(new List<BsonDocument>());
        var where = new WhereNode(new Dictionary<string, object?> { ["Secret"] = new Dictionary<string, object?> { ["eq"] = "s-one" } });

        var result = await Engine().UpdateManyAsync(Product(), new UpdateManyCommand("updateManyProduct", where, Changes(), """{"Secret":"s-one"}"""));

        result.Acknowledged.Should().BeFalse();
        _repo.Verify(r => r.GetItemsAsync(
            "Products", It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument?>(),
            It.IsAny<BsonDocument?>(), It.IsAny<int>(), It.IsAny<int>()), Times.Once);
    }
}
