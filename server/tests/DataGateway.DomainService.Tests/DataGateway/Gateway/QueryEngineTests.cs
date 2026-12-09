using System.Collections.Immutable;
using Blocks.Genesis.DataAccess;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Conversion;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using FluentAssertions;
using HotChocolate.Execution.Processing;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using DataGateway.DomainService.Tests.Infrastructure;
using static DataGateway.DomainService.Tests.TestSupport;
using SortDirection = DataGateway.DomainService.Models.SortDirection;

namespace DataGateway.DomainService.Tests.Gateway;

/// <summary>The query half of the gateway engine, called without GraphQL.</summary>
[Collection("ContextSerial")]
public class QueryEngineTests : IDisposable
{
    private readonly Mock<IGqlDbRepository> _repo = new();

    public void Dispose()
    {
        ClearContext();
        _logs.Dispose();
        GC.SuppressFinalize(this);
    }

    private MongoGatewayDataEngine Engine() =>
        new(_repo.Object, Resolver(), Principals(), NullLogger.Instance);

    private BsonDocument? _projection;

    private void SetupRepo(List<BsonDocument> docs)
    {
        _repo.Setup(r => r.GetItemsAsync(
                It.IsAny<string>(),
                It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument>(),
                It.IsAny<int>(),
                It.IsAny<int>()))
            .Callback<string, FilterDefinition<BsonDocument>, BsonDocument, BsonDocument, int, int>(
                (_, _, _, projection, _, _) => _projection = projection)
            .ReturnsAsync(docs);
        _repo.Setup(r => r.CountAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>()))
            .ReturnsAsync(docs.Count);
    }

    private static BsonDocument Doc(string name) =>
        new() { { "_id", Guid.NewGuid().ToString() }, { "Name", name } };

    private static QueryCommand Command(IReadOnlyList<string> select) =>
        new("getPersons", null, null, null, null, select);

    [Fact]
    public async Task ReadDenied_ThrowsGatewayForbidden()
    {
        ClearContext();
        SetBlocksCloud(false);
        var schema = Schema(read: SchemaAccessLevel.Custom, fields: new() { Field("Name") });

        var act = () => Engine().QueryAsync(new EntityModel(schema, null), Command(["Name"]));

        var ex = await act.Should().ThrowAsync<GatewayException>();
        ex.Which.Code.Should().Be(GraphQlConstant.ForbiddenErrorCode);
        _repo.Verify(r => r.GetItemsAsync(
            It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument>(),
            It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task EmptySelect_ReadsLikeToday()
    {
        ClearContext();
        SetBlocksCloud(true);
        var schema = Schema(fields: new() { Field("Name") });
        SetupRepo([Doc("Alice"), Doc("Bob")]);

        // Today: `{ getPersons { totalCount } }` selects no items, so the projection is empty.
        var doc = Utf8GraphQLParser.Parse("{ getPersons { totalCount } }");
        var fieldNode = (FieldNode)((OperationDefinitionNode)doc.Definitions[0]).SelectionSet.Selections[0];
        var selection = new Mock<ISelection>();
        selection.Setup(s => s.SyntaxNode).Returns(fieldNode);
        var field = new Mock<IObjectField>();
        field.Setup(f => f.Name).Returns("getPersons");
        selection.Setup(s => s.Field).Returns(field.Object);
        var ctx = new Mock<IResolverContext>();
        ctx.Setup(c => c.Selection).Returns(selection.Object);
        ctx.Setup(c => c.ScopedContextData).Returns(ImmutableDictionary<string, object?>.Empty);
        var viaAdapter = await new QueryService(_repo.Object, Resolver(), Principals(), NullLogger<QueryService>.Instance)
            .GetDataAsync(ctx.Object, schema);
        var adapterProjection = _projection;

        var viaEngine = await Engine().QueryAsync(new EntityModel(schema, null), Command([]));

        viaEngine.Items.Should().BeEquivalentTo(viaAdapter.Items);
        viaEngine.Items.Should().HaveCount(2);
        viaEngine.PageNo.Should().Be(viaAdapter.PageNo);
        viaEngine.PageSize.Should().Be(viaAdapter.PageSize);
        _projection!.ToJson().Should().Be(adapterProjection!.ToJson());
        (await viaEngine.GetTotalCountAsync()).Should().Be(2);
    }

    // ---- paging: the page-size cap (default 1000) and the paging errors ----

    private const string ClampTemplate =
        "Data Gateway page size clamped for tenant {TenantId}, schema {SchemaName}: requested {RequestedPageSize}, effective {EffectivePageSize}";

    private const string ConfigTemplate =
        "DataGateway:MaxPageSize {ConfiguredValue} is not a positive integer; using the default {DefaultMaxPageSize}";

    private readonly RecordingLoggerProvider _logs = new();

    private MongoGatewayDataEngine CappedEngine(int? maxPageSize) =>
        new(_repo.Object, Resolver(), Principals(), _logs.CreateLogger("MongoGatewayDataEngine"), maxPageSize);

    private static QueryCommand Paging(int? pageNo, int? pageSize) =>
        new("getPersons", null, null, pageNo, pageSize, ["Name"]);

    /// <summary>A signed-in caller of tenant-1 on a Public schema, with one stored row.</summary>
    private SchemaDefinitionExtended PagingSetup()
    {
        ClearContext();
        SetBlocksCloud(true);
        SetContext(tenantId: "tenant-1");
        SetupRepo([Doc("Alice")]);
        return Schema(fields: new() { Field("Name") });
    }

    private void VerifyRead(int skip, int limit) =>
        _repo.Verify(r => r.GetItemsAsync(
            "Persons", It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument>(),
            It.IsAny<BsonDocument>(), skip, limit), Times.Once);

    private void VerifyNoRepositoryCall()
    {
        _repo.Verify(r => r.GetItemsAsync(
            It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument>(),
            It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
        _repo.Verify(r => r.CountAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>()), Times.Never);
    }

    // RecordedLog drops {OriginalFormat}, so a template is recognised by its fixed opening text.
    private List<RecordedLog> Warnings(string template) =>
        _logs.Logs.Where(l => l.Level == LogLevel.Warning
            && l.Message.StartsWith(template[..template.IndexOf('{', StringComparison.Ordinal)], StringComparison.Ordinal)).ToList();

    /// <summary>H1 (E1), H2 (E2, E13), H3 (E3), H4 (E4), H6 (E5), H8 (E8), H13 (E12): skip/limit read and pageNo/pageSize reported.</summary>
    [Theory]
    [InlineData(null, 3, 7, 14, 7, 3)]          // H1 E1
    [InlineData(null, null, null, 0, 10, 1)]    // H2 E2
    [InlineData(5, null, null, 0, 5, 1)]        // H2 E13: a cap below 10 bounds the default page
    [InlineData(null, 1, 0, 0, 1000, 1)]        // H3 E3
    [InlineData(null, 2, 0, 1000, 1000, 2)]     // H3: skip = (pageNo-1) x cap
    [InlineData(null, 2, 5000, 1000, 1000, 2)]  // H4 E4
    [InlineData(null, null, 50, 0, 50, 1)]      // H6 E5
    [InlineData(200, 1, 0, 0, 200, 1)]          // H8 E8
    [InlineData(200, 1, 500, 0, 200, 1)]        // H8: a configured cap clamps larger sizes
    [InlineData(null, 3, null, 20, 10, 3)]      // H13 E12
    public async Task Paging_ReadsAndReportsTheEffectivePage(
        int? cap, int? pageNo, int? pageSize, int expectedSkip, int expectedLimit, int expectedPageNo)
    {
        var schema = PagingSetup();

        var result = await CappedEngine(cap).QueryAsync(new EntityModel(schema, null), Paging(pageNo, pageSize));

        VerifyRead(expectedSkip, expectedLimit);
        result.PageNo.Should().Be(expectedPageNo);
        result.PageSize.Should().Be(expectedLimit);
    }

    /// <summary>C7, C10: every accepted input reads between 1 and the cap rows, never 0, and int.MaxValue does not overflow.</summary>
    [Theory]
    [InlineData(1, null, 10)]
    [InlineData(1, 0, 1000)]
    [InlineData(1, 1, 1)]
    [InlineData(1, 1000, 1000)]
    [InlineData(1, 1001, 1000)]
    [InlineData(1, int.MaxValue, 1000)]
    [InlineData(2, null, 10)]
    [InlineData(2, 0, 1000)]
    [InlineData(2, 1, 1)]
    [InlineData(2, 1000, 1000)]
    [InlineData(2, 1001, 1000)]
    [InlineData(2, int.MaxValue, 1000)]
    public async Task Paging_LimitIsAlwaysBetweenOneAndTheCap(int pageNo, int? pageSize, int expectedLimit)
    {
        var schema = PagingSetup();
        var limits = new List<int>();
        var skips = new List<int>();
        _repo.Setup(r => r.GetItemsAsync(
                It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()))
            .Callback<string, FilterDefinition<BsonDocument>, BsonDocument, BsonDocument, int, int>(
                (_, _, _, _, skip, limit) => { skips.Add(skip); limits.Add(limit); })
            .ReturnsAsync([Doc("Alice")]);

        var result = await CappedEngine(null).QueryAsync(new EntityModel(schema, null), Paging(pageNo, pageSize));

        limits.Should().ContainSingle().Which.Should().BeInRange(1, MongoGatewayDataEngine.DefaultMaxPageSize).And.Be(expectedLimit);
        skips.Single().Should().Be((pageNo - 1) * limits.Single());
        result.PageSize.Should().Be(limits.Single());
    }

    /// <summary>H7 at the engine: no configured value means a cap of 1000.</summary>
    [Fact]
    public async Task NoConfiguredCap_UsesTheDefaultOf1000()
    {
        var schema = PagingSetup();

        await CappedEngine(null).QueryAsync(new EntityModel(schema, null), Paging(1, int.MaxValue));

        MongoGatewayDataEngine.DefaultMaxPageSize.Should().Be(1000);
        VerifyRead(0, 1000);
    }

    /// <summary>C1 (E7): a pageNo below 1, with or without pageSize, is a VALIDATION_ERROR with no repository call.</summary>
    [Theory]
    [InlineData(0, 10)]
    [InlineData(0, null)]
    [InlineData(-1, 10)]
    [InlineData(0, -1)] // both invalid: the pageNo error wins
    public async Task InvalidPageNo_IsRefused_WithoutARead(int pageNo, int? pageSize)
    {
        var schema = PagingSetup();

        var act = () => CappedEngine(null).QueryAsync(new EntityModel(schema, null), Paging(pageNo, pageSize));

        var ex = (await act.Should().ThrowAsync<GatewayException>()).Which;
        ex.Code.Should().Be(GraphQlConstant.ValidationErrorErrorCode);
        ex.Message.Should().Be("'pageNo' must be 1 or greater.");
        ex.FieldErrors.Should().BeNull();
        VerifyNoRepositoryCall();
    }

    /// <summary>C2 (E6): a negative pageSize is a VALIDATION_ERROR with no repository call.</summary>
    [Theory]
    [InlineData(1, -1)]
    [InlineData(null, -5)]
    [InlineData(1, int.MinValue)]
    public async Task NegativePageSize_IsRefused_WithoutARead(int? pageNo, int pageSize)
    {
        var schema = PagingSetup();

        var act = () => CappedEngine(null).QueryAsync(new EntityModel(schema, null), Paging(pageNo, pageSize));

        var ex = (await act.Should().ThrowAsync<GatewayException>()).Which;
        ex.Code.Should().Be(GraphQlConstant.ValidationErrorErrorCode);
        ex.Message.Should().Be("'pageSize' must be 0 or greater.");
        ex.FieldErrors.Should().BeNull();
        VerifyNoRepositoryCall();
    }

    /// <summary>The paging messages must not look like document errors, which the HTTP formatter maps to 400 (C5).</summary>
    [Theory]
    [InlineData("'pageNo' must be 1 or greater.")]
    [InlineData("'pageSize' must be 0 or greater.")]
    public void PagingMessages_AreNotGraphQlDocumentErrors(string message) =>
        GatewayFailureKind
            .IsGraphQlDocumentError(GraphQlConstant.ValidationErrorErrorCode, message).Should().BeFalse();

    /// <summary>C4: RLS denial keeps priority over invalid paging.</summary>
    [Fact]
    public async Task ReadDenied_WithInvalidPaging_StillForbidden()
    {
        ClearContext();
        SetBlocksCloud(false);
        var schema = Schema(read: SchemaAccessLevel.Custom, fields: new() { Field("Name") });

        var act = () => CappedEngine(null).QueryAsync(new EntityModel(schema, null), Paging(0, -1));

        var ex = await act.Should().ThrowAsync<GatewayException>();
        ex.Which.Code.Should().Be(GraphQlConstant.ForbiddenErrorCode);
        VerifyNoRepositoryCall();
    }

    /// <summary>Order-conversion and filter errors keep priority over invalid paging (spec §3 constraints, §6.2).</summary>
    [Fact]
    public async Task OrderError_WithInvalidPaging_StillTheOrderError()
    {
        var schema = PagingSetup();
        var command = new QueryCommand("getPersons", null, [new OrderItem("Nope", global::DataGateway.DomainService.Models.SortDirection.ASC)], 0, -1, ["Name"]);

        var act = () => CappedEngine(null).QueryAsync(new EntityModel(schema, null), command);

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Contain("'Nope' is not defined");
        VerifyNoRepositoryCall();
    }

    /// <summary>H5, C11: one clamp Warning per list read, carrying only tenant, schema, requested and effective size.</summary>
    [Fact]
    public async Task AboveTheCap_LogsOneClampWarning_WithOnlyTheFourFields()
    {
        var schema = PagingSetup();
        var command = new QueryCommand("getPersons", null, null, 2, 5000, ["Name"],
            LegacyFilterJson: """{ "Name": "secret-filter-value" }""", LegacySortJson: """{ "Name": 1 }""");

        await CappedEngine(null).QueryAsync(new EntityModel(schema, null), command);

        var warning = Warnings(ClampTemplate).Should().ContainSingle().Subject;
        warning.Category.Should().Be("MongoGatewayDataEngine");
        warning.Message.Should().Be("Data Gateway page size clamped for tenant tenant-1, schema Person: requested 5000, effective 1000");
        warning.Fields.Keys.Should().BeEquivalentTo("TenantId", "SchemaName", "RequestedPageSize", "EffectivePageSize");
        warning.AllText().Should().NotContain("Alice").And.NotContain("secret-filter-value").And.NotContain("user-1").And.NotContain("user@x.com");
    }

    /// <summary>C12: a pageSize of 0, within the cap, at the cap or absent logs no clamp Warning.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1000)]
    [InlineData(null)]
    public async Task ZeroOrWithinTheCap_LogsNoClampWarning(int? pageSize)
    {
        var schema = PagingSetup();

        await CappedEngine(null).QueryAsync(new EntityModel(schema, null), Paging(1, pageSize));

        Warnings(ClampTemplate).Should().BeEmpty();
    }

    /// <summary>C6 (E9), C11: a cap of 0 or below falls back to 1000 with exactly one Warning per engine, however many reads.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task NonPositiveCap_FallsBackTo1000_AndWarnsOncePerEngine(int configured)
    {
        var schema = PagingSetup();

        var engine = CappedEngine(configured);
        await engine.QueryAsync(new EntityModel(schema, null), Paging(1, 5000));
        await engine.QueryAsync(new EntityModel(schema, null), Paging(1, 0));
        await engine.QueryAsync(new EntityModel(schema, null), Paging(1, 10));

        _repo.Verify(r => r.GetItemsAsync(
            "Persons", It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument>(),
            It.IsAny<BsonDocument>(), 0, 1000), Times.Exactly(2));
        var config = Warnings(ConfigTemplate).Should().ContainSingle().Subject;
        config.Message.Should().Be($"DataGateway:MaxPageSize {configured} is not a positive integer; using the default 1000");
        config.Fields.Keys.Should().BeEquivalentTo("ConfiguredValue", "DefaultMaxPageSize");
        Warnings(ClampTemplate).Should().ContainSingle().Which.Message.Should().EndWith("requested 5000, effective 1000");
    }

    /// <summary>A positive configured cap or none logs no configuration Warning (MutationService passes none).</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(200)]
    public void ValidOrMissingCap_LogsNothingAtConstruction(int? configured)
    {
        _ = CappedEngine(configured);

        _logs.Logs.Should().BeEmpty();
    }

    /// <summary>C9: a capped read makes one GetItemsAsync and counts only when the total is asked for, once.</summary>
    [Fact]
    public async Task CappedRead_CountsOnlyWhenAsked()
    {
        var schema = PagingSetup();

        var result = await CappedEngine(null).QueryAsync(new EntityModel(schema, null), Paging(1, 0));

        VerifyRead(0, 1000);
        _repo.Verify(r => r.CountAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>()), Times.Never);
        await result.GetTotalCountAsync();
        await result.GetTotalCountAsync();
        _repo.Verify(r => r.CountAsync("Persons", It.IsAny<FilterDefinition<BsonDocument>>()), Times.Once);
        _repo.Verify(r => r.GetItemsAsync(
            It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument>(),
            It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()), Times.Once);
    }

    // ---- column rules on where / order and the legacy arguments (spec #270) ----

    private const string BruttoRefusal = "Field 'brutto' cannot be used in 'where' or 'order': a column access rule protects it.";

    /// <summary>
    /// Product: <c>brutto</c> (Float) has its own Custom read level and a read column rule for admins only; Title and
    /// the DTO <c>Supplier</c> (with a Custom-level, admins-only <c>Rating</c>) are otherwise left at Inherited.
    /// </summary>
    private static EntityModel Product()
    {
        var adminOnly = Group(PolicyLogicalOperator.AND, Rule(ConditionSource.AUTH, "roles", PolicyOperator.CONTAIN, staticValue: "admin"));
        return new EntityModel(Schema(
            schemaName: "Product",
            collectionName: "Products",
            fields: new()
            {
                Field("ItemId"),
                Field("Title"),
                Field("brutto", "Float", read: SchemaAccessLevel.Custom),
                Field("Supplier", "Supplier", children: [Field("Name"), Field("Rating", "Int", read: SchemaAccessLevel.Custom)]),
            },
            policies: new()
            {
                Policy(PolicyType.CLS, PolicyOperation.READ, ["brutto"], adminOnly, priority: 1, name: "brutto-read"),
                Policy(PolicyType.CLS, PolicyOperation.READ, ["Supplier.Rating"], adminOnly, priority: 1, name: "rating-read"),
            }),
            null);
    }

    private static Dictionary<string, object?> Op(string op, object value) => new() { [op] = value };

    private static QueryCommand ProductQuery(
        WhereNode? where = null, IReadOnlyList<OrderItem>? order = null, string? legacyFilter = null, string? legacySort = null,
        int? pageNo = null) =>
        new("getProducts", where, order, pageNo, null, ["ItemId", "Title"], legacyFilter, legacySort);

    private void VerifyNoRead()
    {
        _repo.Verify(r => r.GetItemsAsync(
            It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument>(),
            It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
        _repo.Verify(r => r.CountAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>()), Times.Never);
        _repo.VerifyNoOtherCalls();
    }

    /// <summary>A signed-in caller who is not the root tenant; <paramref name="roles"/> decide the column rules.</summary>
    private void NonRootCaller(params string[] roles)
    {
        ClearContext();
        SetBlocksCloud(false);
        SetContext(roles: roles);
        SetupRepo([Doc("Alice")]);
    }

    /// <summary>Runs a list query inside its own activity and returns the Mongo query the engine logged for it.</summary>
    private async Task<string> MongoQueryOfAsync(EntityModel entity, QueryCommand command)
    {
        using var activity = new System.Diagnostics.Activity("request").Start();
        var result = await Engine().QueryAsync(entity, command);
        await result.GetTotalCountAsync();
        return GatewayOperationActivity.GetOrCreate(activity).MongoQuery;
    }

    /// <summary>
    /// E1 (spec #311 C1, C2, C9): a where on a protected number. For a caller the rule does not grant, the value counts
    /// as null on every row, so every probe builds the same query, with no trace of the probed value. For the admin
    /// (token-only rule: the fast path) the filter is the plain conversion.
    /// </summary>
    [Fact]
    public async Task WhereOnProtectedField_NoProbeChangesTheQuery_AdminGetsThePlainFilter()
    {
        NonRootCaller("user");
        var queries = new List<string>();
        foreach (var n in new[] { 1.0, 2500.0, 4000.0, 4001.0, 1_000_000.0 })
        {
            var where = new WhereNode(new Dictionary<string, object?> { ["ItemId"] = Op("eq", "p1"), ["brutto"] = Op("gte", n) });
            queries.Add(await MongoQueryOfAsync(Product(), ProductQuery(where)));
        }

        queries.Should().AllBe(queries[0]);
        queries[0].Should().NotContain("brutto").And.Contain("\"$exists\" : false");

        NonRootCaller("admin");
        var probe = new WhereNode(new Dictionary<string, object?> { ["brutto"] = Op("gt", 4000.0) });
        var adminQuery = await MongoQueryOfAsync(Product(), ProductQuery(probe));
        adminQuery.Should().Contain(WhereToMongoFilterConverter.Convert(probe, Product().Schema)!.ToString());
    }

    private IReadOnlyList<BsonDocument>? _pipeline;

    private void SetupPipelineRepo(List<BsonDocument> docs) =>
        _repo.Setup(r => r.GetItemsByPipelineAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<BsonDocument>>(), It.IsAny<CancellationToken>()))
            .Callback<string, IReadOnlyList<BsonDocument>, CancellationToken>((_, pipeline, _) => _pipeline = pipeline)
            .ReturnsAsync(docs);

    private void VerifyFind(Times times) =>
        _repo.Verify(r => r.GetItemsAsync(
            It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument>(),
            It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()), times);

    private void VerifyAggregation(Times times) =>
        _repo.Verify(r => r.GetItemsByPipelineAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<BsonDocument>>(), It.IsAny<CancellationToken>()), times);

    /// <summary>
    /// Spec #312 P1, P2, H12 (was spec #311 C4): an order on a protected field off the fast path is one aggregation with
    /// the computed key, in sequence after the plain items, and nothing else is read; totalCount is still one count on
    /// the same filter.
    /// </summary>
    [Fact]
    public async Task OrderOnProtectedField_OffTheFastPath_IsOneAggregation()
    {
        NonRootCaller();
        SetupPipelineRepo([Doc("Alice")]);

        var result = await Engine().QueryAsync(Product(), ProductQuery(order: [new OrderItem("Title", SortDirection.ASC), new OrderItem("brutto", SortDirection.DESC)]));
        await result.GetTotalCountAsync();

        result.Items.Should().HaveCount(1);
        VerifyFind(Times.Never());
        VerifyAggregation(Times.Once());
        _pipeline!.Select(stage => stage.GetElement(0).Name).Should().Equal("$match", "$addFields", "$sort", "$skip", "$limit", "$project");
        _pipeline[1]["$addFields"].Should().Be(BsonDocument.Parse("""{ __sk1: { $literal: null } }"""));
        _pipeline[2]["$sort"].Should().Be(BsonDocument.Parse("""{ Title: 1, __sk1: -1, _id: 1 }"""));
        _pipeline[5]["$project"].Should().Be(BsonDocument.Parse("""{ ItemId: 1, Title: 1 }"""));
        // C5: no $count or $facet stage; totalCount is the plain count of the $match filter.
        _repo.Verify(r => r.CountAsync("Products", It.Is<FilterDefinition<BsonDocument>>(f => Rendered(f) == _pipeline[0]["$match"])), Times.Once);
    }

    private static BsonDocument? Rendered(FilterDefinition<BsonDocument> filter) =>
        (filter as BsonDocumentFilterDefinition<BsonDocument>)?.Document;

    /// <summary>C4, H6: the aggregation's $limit is the page size, clamped to the cap exactly as a find's.</summary>
    [Theory]
    [InlineData(5000, 1000)]
    [InlineData(0, 1000)]
    [InlineData(null, 10)]
    [InlineData(25, 25)]
    public async Task Aggregation_LimitIsClampedToTheCap(int? pageSize, int limit)
    {
        NonRootCaller();
        SetupPipelineRepo([Doc("Alice")]);
        var command = new QueryCommand("getProducts", null, [new OrderItem("brutto", SortDirection.ASC)], 2, pageSize, ["ItemId"]);

        await Engine().QueryAsync(Product(), command);

        _pipeline![3]["$skip"].AsInt32.Should().Be(limit);
        _pipeline[4]["$limit"].AsInt32.Should().Be(limit).And.BeLessThanOrEqualTo(MongoGatewayDataEngine.DefaultMaxPageSize);
    }

    /// <summary>C3: a V the translator cannot reproduce keeps today's refusal, and the repository is never called.</summary>
    [Fact]
    public async Task OrderOffTheFastPath_UntranslatableVisibility_RefusedAsToday_NoRead()
    {
        NonRootCaller();
        // A rule whose filter is a $regex on a number: MongoDB itself rejects it, so the sort cannot reproduce it.
        var entity = Product();
        entity.Schema.Policies.Single(p => p.PolicyName == "brutto-read").RuleGroup =
            Group(PolicyLogicalOperator.AND, Rule(ConditionSource.SCHEMA_FIELD, "Title", PolicyOperator.CONTAIN, staticValue: 100.0));

        var act = () => Engine().QueryAsync(entity, ProductQuery(order: [new OrderItem("brutto", SortDirection.DESC)]));

        var ex = (await act.Should().ThrowAsync<GatewayException>()).Which;
        ex.Code.Should().Be(GraphQlConstant.ForbiddenErrorCode);
        ex.Message.Should().Be(BruttoRefusal);
        VerifyNoRead();
    }

    /// <summary>C9: the root tenant (an impersonated token) keeps the find with the stored-value sort.</summary>
    [Fact]
    public async Task RootTenant_OrderOnTheProtectedField_StaysAFind()
    {
        ClearContext();
        SetBlocksCloud(false);
        SetContext(impersonated: true);
        SetupRepo([Doc("Alice")]);

        await Engine().QueryAsync(Product(), ProductQuery(order: [new OrderItem("brutto", SortDirection.DESC)]));

        VerifyFind(Times.Once());
        VerifyAggregation(Times.Never());
    }

    /// <summary>
    /// C10: a repository without the aggregation member refuses the read with <see cref="NotSupportedException"/>,
    /// which the transports answer as an unexpected error; it never falls back to a stored-value sort.
    /// </summary>
    [Fact]
    public async Task RepositoryWithoutTheAggregation_Throws_NeverSortsOnStoredValues()
    {
        NonRootCaller();
        var repository = new Mock<IGqlDbRepository> { CallBase = true };

        var act = () => new MongoGatewayDataEngine(repository.Object, Resolver(), Principals(), NullLogger.Instance)
            .QueryAsync(Product(), ProductQuery(order: [new OrderItem("brutto", SortDirection.DESC)]));

        (await act.Should().ThrowAsync<NotSupportedException>()).Which.Message.Should().Contain("can't run a sorted aggregation");
        repository.Verify(r => r.GetItemsAsync(
            It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument>(),
            It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    /// <summary>P1, H8: a where on the protected field with no order on it, and unprotected orders, stay a find.</summary>
    [Fact]
    public async Task WithoutAProtectedOrder_StaysAFind()
    {
        NonRootCaller();
        var where = new WhereNode(new Dictionary<string, object?> { ["brutto"] = Op("gt", 1.0) });

        await Engine().QueryAsync(Product(), ProductQuery(where, [new OrderItem("Title", SortDirection.DESC), new OrderItem("ItemId", SortDirection.ASC)]));
        await Engine().QueryAsync(Product(), ProductQuery(where));

        VerifyFind(Times.Exactly(2));
        VerifyAggregation(Times.Never());
    }

    /// <summary>E2 (spec #311 H2, spec #312 P1, H8): the same order for the admin, whose token-only rule is the fast path: a find.</summary>
    [Fact]
    public async Task OrderOnProtectedField_FastPath_Reads()
    {
        NonRootCaller("admin");

        var result = await Engine().QueryAsync(Product(), ProductQuery(order: [new OrderItem("brutto", SortDirection.DESC)]));

        result.Items.Should().HaveCount(1);
        VerifyFind(Times.Once());
        VerifyAggregation(Times.Never());
    }

    /// <summary>E3 (spec #311 H8): inside nested and / or, and inside a DTO filter (named Dto.Field), each condition on its own.</summary>
    [Fact]
    public async Task WhereOnProtectedField_InsideAndOrAndDto_JudgedOnNull()
    {
        NonRootCaller();
        var nested = new WhereNode(new Dictionary<string, object?>
        {
            ["and"] = new List<object?>
            {
                new Dictionary<string, object?> { ["Title"] = Op("eq", "a") },
                new Dictionary<string, object?>
                {
                    ["or"] = new List<object?> { new Dictionary<string, object?> { ["brutto"] = Op("lt", 10.0) } },
                },
            },
        });
        var dto = new WhereNode(new Dictionary<string, object?>
        {
            ["Supplier"] = new Dictionary<string, object?> { ["Rating"] = Op("gte", 4), ["Name"] = Op("eq", "Acme") },
        });

        var byNested = await MongoQueryOfAsync(Product(), ProductQuery(nested));
        var byDto = await MongoQueryOfAsync(Product(), ProductQuery(dto));

        byNested.Should().Contain("\"Title\" : { \"$eq\" : \"a\" }").And.NotContain("brutto");
        byDto.Should().Contain("\"Supplier.Name\" : { \"$eq\" : \"Acme\" }").And.NotContain("Rating");
    }

    /// <summary>E5 (C9): a legacy filter or sort on a protecting entity, even next to a valid typed where.</summary>
    [Theory]
    [InlineData("""{"brutto":{"$gt":4000}}""", null, "input.filter")]
    [InlineData("""{"Title":"a"}""", """{"Title":1}""", "input.filter")]
    [InlineData(null, """{"ItemId":1}""", "input.sort")]
    [InlineData("""{"ItemId":"p1"}""", """{"Title":-1}""", "input.sort")]
    public async Task LegacyArguments_OnAProtectingEntity_Refused_EvenWithATypedWhere(string? filter, string? sort, string argument)
    {
        NonRootCaller();
        var typed = new WhereNode(new Dictionary<string, object?> { ["Title"] = Op("eq", "a") });

        var alone = () => Engine().QueryAsync(Product(), ProductQuery(legacyFilter: filter, legacySort: sort));
        var withTyped = () => Engine().QueryAsync(Product(), ProductQuery(typed, legacyFilter: filter, legacySort: sort));

        var expected = $"Argument '{argument}' cannot be used on this entity: a column access rule protects some of its fields. Use 'where' and 'order' instead.";
        (await alone.Should().ThrowAsync<GatewayException>()).Which.Message.Should().Be(expected);
        (await withTyped.Should().ThrowAsync<GatewayException>()).Which.Message.Should().Be(expected);
        VerifyNoRead();
    }

    /// <summary>H7, H8: the by-id legacy filter and not-supplied legacy values read as before.</summary>
    [Theory]
    [InlineData("""{"ItemId":"p1"}""", null)]
    [InlineData("""{"_id":"p1"}""", "{}")]
    [InlineData("{}", "{}")]
    [InlineData(" {} ", null)]
    [InlineData(null, null)]
    [InlineData("  ", "  ")]
    [InlineData("", "")]
    public async Task LegacyByIdOrNotSupplied_ReadsAsBefore(string? filter, string? sort)
    {
        NonRootCaller();

        var result = await Engine().QueryAsync(Product(), ProductQuery(legacyFilter: filter, legacySort: sort));

        result.Items.Should().HaveCount(1);
    }

    /// <summary>E6 (C10): an unknown field, invalid paging and a row-rule refusal keep their own errors.</summary>
    [Fact]
    public async Task ExistingErrors_KeepPriorityOverTheColumnGuard()
    {
        NonRootCaller();
        var protectedWhere = new WhereNode(new Dictionary<string, object?> { ["brutto"] = Op("gt", 1.0) });
        var unknown = new WhereNode(new Dictionary<string, object?> { ["brutto"] = Op("gt", 1.0), ["Nope"] = Op("eq", "x") });

        // Spec #311 C12: with an order off the fast path too, which the guard refuses after these errors.
        IReadOnlyList<OrderItem> protectedOrder = [new OrderItem("brutto", SortDirection.DESC)];
        var byUnknown = () => Engine().QueryAsync(Product(), ProductQuery(unknown, protectedOrder));
        var byPaging = () => Engine().QueryAsync(Product(), ProductQuery(protectedWhere, protectedOrder, pageNo: 0));
        // The converter's own error, which the transports answer as VALIDATION_ERROR.
        await byUnknown.Should().ThrowAsync<InvalidWhereFilterException>().WithMessage("*'Nope'*");
        var pagingError = (await byPaging.Should().ThrowAsync<GatewayException>()).Which;

        pagingError.Message.Should().NotBe(BruttoRefusal);
        pagingError.Message.Should().Contain("pageNo");

        // Read Custom with no row rule: the row rules refuse first, with their own message.
        var denied = Product();
        denied.Schema.ReadAccessLevel = SchemaAccessLevel.Custom;
        var byRowRules = () => Engine().QueryAsync(denied, ProductQuery(protectedWhere, legacyFilter: """{"brutto":1}"""));
        var rowRuleError = (await byRowRules.Should().ThrowAsync<GatewayException>()).Which;
        rowRuleError.Code.Should().Be(GraphQlConstant.ForbiddenErrorCode);
        rowRuleError.Message.Should().NotContain("column access rule");
        VerifyNoRead();
    }

    /// <summary>E7 (H6): the root tenant (an impersonated token) filters and sorts on the protected field as before.</summary>
    [Fact]
    public async Task RootTenant_FiltersAndSortsOnTheProtectedField()
    {
        ClearContext();
        SetBlocksCloud(false);
        SetContext(impersonated: true);
        SetupRepo([Doc("Alice"), Doc("Bob")]);
        var where = new WhereNode(new Dictionary<string, object?> { ["brutto"] = Op("gt", 4000.0) });

        var typed = await Engine().QueryAsync(Product(), ProductQuery(where, [new OrderItem("brutto", SortDirection.DESC)]));
        var legacy = await Engine().QueryAsync(Product(), ProductQuery(legacyFilter: """{"brutto":{"$gt":4000}}""", legacySort: """{"brutto":-1}"""));

        typed.Items.Should().HaveCount(2);
        legacy.Items.Should().HaveCount(2);
        (await typed.GetTotalCountAsync()).Should().Be(2);
    }

    /// <summary>E8 (H5): the id and unprotected fields filter and sort as before, totalCount included.</summary>
    [Fact]
    public async Task IdAndUnprotectedFields_ReadAsBefore()
    {
        NonRootCaller();
        var where = new WhereNode(new Dictionary<string, object?>
        {
            ["ItemId"] = Op("eq", "p1"),
            ["Title"] = Op("startsWith", "A"),
            ["Supplier"] = new Dictionary<string, object?> { ["Name"] = Op("eq", "Acme") },
        });

        var result = await Engine().QueryAsync(Product(), ProductQuery(where, [new OrderItem("Title", SortDirection.ASC), new OrderItem("ItemId", SortDirection.DESC)]));

        result.Items.Should().HaveCount(1);
        (await result.GetTotalCountAsync()).Should().Be(1);
    }
}
