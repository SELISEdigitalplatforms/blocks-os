using Blocks.Genesis.Entities.Data;
using Blocks.Genesis.DataAccess.Evaluation;
using System.Diagnostics;
using DataGateway.DomainService.Helpers;
using System.Collections.Immutable;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using FluentAssertions;
using HotChocolate;
using HotChocolate.Execution.Processing;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Services;

/// <summary>
/// Exercises <see cref="QueryService"/> end to end with a mocked repository and a
/// HotChocolate resolver context. Selection syntax nodes are produced by the real parser.
/// </summary>
[Collection("ContextSerial")]
public class QueryServiceTests
{
    private readonly Mock<IGqlDbRepository> _repo = new();
    private readonly QueryService _service;

    public QueryServiceTests()
    {
        _service = new QueryService(_repo.Object, Resolver(), Principals(), NullLogger<QueryService>.Instance);
    }

    private static FieldNode ParseQueryField(string query)
    {
        var doc = Utf8GraphQLParser.Parse(query);
        var op = (OperationDefinitionNode)doc.Definitions[0];
        return (FieldNode)op.SelectionSet.Selections[0];
    }

    private static Mock<IResolverContext> Context(
        string query = "{ getPersons { items { Name Age } } }",
        DynamicQueryInput? input = null,
        object? where = null,
        object? order = null,
        PaginationInput? paging = null)
    {
        var fieldNode = ParseQueryField(query);
        var selection = new Mock<ISelection>();
        selection.Setup(s => s.SyntaxNode).Returns(fieldNode);
        var field = new Mock<IObjectField>();
        field.Setup(f => f.Name).Returns(fieldNode.Name.Value);
        selection.Setup(s => s.Field).Returns(field.Object);
        var ctx = new Mock<IResolverContext>();
        ctx.Setup(c => c.Selection).Returns(selection.Object);
        ctx.Setup(c => c.ScopedContextData).Returns(ImmutableDictionary<string, object?>.Empty);
        ctx.Setup(c => c.ArgumentValue<DynamicQueryInput?>(GraphQlConstant.InputFieldName)).Returns(input);
        ctx.Setup(c => c.ArgumentValue<object?>(GraphQlConstant.WhereFieldName)).Returns(where);
        ctx.Setup(c => c.ArgumentValue<object?>(GraphQlConstant.OrderFieldName)).Returns(order);
        ctx.Setup(c => c.ArgumentValue<PaginationInput?>(GraphQlConstant.PagingFieldName)).Returns(paging);
        return ctx;
    }

    private void SetupRepo(List<BsonDocument> docs, long count)
    {
        _repo.Setup(r => r.GetItemsAsync(
                It.IsAny<string>(),
                It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument>(),
                It.IsAny<int>(),
                It.IsAny<int>()))
            .ReturnsAsync(docs);
        _repo.Setup(r => r.CountAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>()))
            .ReturnsAsync(count);
    }

    private static BsonDocument Doc(string name, int age) =>
        new() { { "_id", Guid.NewGuid().ToString() }, { "Name", name }, { "Age", age } };

    [Fact]
    public async Task GetDataAsync_Public_ReturnsMappedItems_WithClsPath()
    {
        ClearContext();
        SetBlocksCloud(false);
        try
        {
            var schema = Schema(fields: new() { Field("Name"), Field("Age", "Int") });
            SetupRepo(new List<BsonDocument> { Doc("Alice", 30), Doc("Bob", 25) }, 2);

            var result = await _service.GetDataAsync(Context().Object, schema);

            (await result.GetTotalCountAsync()).Should().Be(2);
            result.Items.Should().HaveCount(2);
            result.PageNo.Should().Be(1);
            result.PageSize.Should().Be(10); // no PageSize supplied => the default page size actually read (A4)
        }
        finally { ClearContext(); }
    }

    [Fact]
    public async Task GetDataAsync_RecordsHowManyDocumentsCameBack()
    {
        ClearContext();
        SetBlocksCloud(false);
        using var activity = new Activity("request").Start();
        try
        {
            var schema = Schema(fields: new() { Field("Name"), Field("Age", "Int") });
            SetupRepo(new List<BsonDocument> { Doc("Alice", 30), Doc("Bob", 25) }, 40_000);

            await _service.GetDataAsync(Context().Object, schema);

            // 2 returned out of 40,000 matched: the pair is what makes a missing-paging report
            // possible, so the returned count has to be the page, not the match count.
            var gatewayOperation = GatewayOperationActivity.GetOrCreate(activity);
            gatewayOperation.DocumentCount.Should().Be(2);
            gatewayOperation.ResponseSize.Should().BeGreaterThan(0);
        }
        finally { ClearContext(); }
    }

    [Fact]
    public async Task GetDataAsync_BlocksCloud_UsesSimpleMapping()
    {
        ClearContext();
        SetBlocksCloud(true);
        try
        {
            var schema = Schema(fields: new() { Field("Name") });
            SetupRepo(new List<BsonDocument> { Doc("Alice", 30) }, 1);

            var result = await _service.GetDataAsync(Context().Object, schema);

            result.Items.Should().HaveCount(1);
            result.Items[0].Should().ContainKey("Name");
        }
        finally { ClearContext(); }
    }

    [Fact]
    public async Task GetDataAsync_InputFilterSortPaging_AppliesPaginationAndFilter()
    {
        ClearContext();
        SetBlocksCloud(true);
        try
        {
            var schema = Schema(fields: new() { Field("Name"), Field("Age", "Int") });
            SetupRepo(new List<BsonDocument> { Doc("Alice", 30) }, 42);

            var input = new DynamicQueryInput
            {
                Filter = "{\"Name\": \"Alice\"}",
                Sort = "{\"Age\": -1}",
                PageNo = 1,
                PageSize = 5
            };
            // paging overrides input page values
            var paging = new PaginationInput { PageNo = 3, PageSize = 7 };

            var result = await _service.GetDataAsync(Context(input: input, paging: paging).Object, schema);

            (await result.GetTotalCountAsync()).Should().Be(42);
            result.PageNo.Should().Be(3);
            result.PageSize.Should().Be(7);
            _repo.Verify(r => r.GetItemsAsync(
                schema.CollectionName,
                It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument>(),
                14, // (3-1)*7
                7), Times.Once);
        }
        finally { ClearContext(); }
    }

    [Fact]
    public async Task GetDataAsync_DoesNotCountUntilTheTotalIsAskedFor()
    {
        ClearContext();
        SetBlocksCloud(false);
        try
        {
            var schema = Schema(fields: new() { Field("Name") });
            SetupRepo(new List<BsonDocument> { Doc("Alice", 30) }, 42);

            var result = await _service.GetDataAsync(Context().Object, schema);
            _repo.Verify(r => r.CountAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>()), Times.Never);

            (await result.GetTotalCountAsync()).Should().Be(42);
            (await result.GetTotalCountAsync()).Should().Be(42);
            _repo.Verify(r => r.CountAsync(schema.CollectionName, It.IsAny<FilterDefinition<BsonDocument>>()), Times.Once);
        }
        finally { ClearContext(); }
    }

    [Fact]
    public async Task GetDataAsync_WithAMaxPageSize_ClampsTheRequestedPage()
    {
        ClearContext();
        SetBlocksCloud(false);
        try
        {
            const int maxPageSize = 1000;
            var service = new QueryService(_repo.Object, Resolver(), Principals(), NullLogger<QueryService>.Instance, maxPageSize);
            var schema = Schema(fields: new() { Field("Name") });
            SetupRepo(new List<BsonDocument> { Doc("Alice", 30) }, 1);
            var paging = new PaginationInput { PageNo = 2, PageSize = maxPageSize + 1 };

            var result = await service.GetDataAsync(Context(paging: paging).Object, schema);

            result.PageSize.Should().Be(maxPageSize);
            _repo.Verify(r => r.GetItemsAsync(
                schema.CollectionName,
                It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument>(),
                maxPageSize, // (2-1) * clamped size
                maxPageSize), Times.Once);
        }
        finally { ClearContext(); }
    }

    /// <summary>
    /// Without a configured maximum the default cap of 1000 applies (H3, H4, H7): a page size of 0 or above the cap
    /// reads the cap, a page within it is read as sent, and the reported page size is the limit actually read.
    /// </summary>
    [Theory]
    [InlineData(1, 5000, 0, 1000)]
    [InlineData(2, 5000, 1000, 1000)]
    [InlineData(1, 0, 0, 1000)]
    [InlineData(3, 7, 14, 7)]
    public async Task GetDataAsync_WithoutAMaxPageSize_PagesWithinTheDefaultCap(int pageNo, int pageSize, int expectedSkip, int expectedLimit)
    {
        ClearContext();
        SetBlocksCloud(false);
        try
        {
            var schema = Schema(fields: new() { Field("Name") });
            SetupRepo(new List<BsonDocument> { Doc("Alice", 30) }, 1);
            var paging = new PaginationInput { PageNo = pageNo, PageSize = pageSize };

            var result = await _service.GetDataAsync(Context(paging: paging).Object, schema);

            result.PageNo.Should().Be(pageNo);
            result.PageSize.Should().Be(expectedLimit);
            _repo.Verify(r => r.GetItemsAsync(
                schema.CollectionName,
                It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument>(),
                expectedSkip,
                expectedLimit), Times.Once);
        }
        finally { ClearContext(); }
    }

    [Fact]
    public async Task GetDataAsync_WithoutAMaxPageSize_OnlyAPageSize_ReadsPageOneOfThatSize()
    {
        ClearContext();
        SetBlocksCloud(false);
        try
        {
            var schema = Schema(fields: new() { Field("Name") });
            SetupRepo(new List<BsonDocument> { Doc("Alice", 30) }, 1);
            var paging = new PaginationInput { PageSize = 50 };

            var result = await _service.GetDataAsync(Context(paging: paging).Object, schema);

            result.PageNo.Should().Be(1);
            result.PageSize.Should().Be(50);
            _repo.Verify(r => r.GetItemsAsync(
                schema.CollectionName,
                It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument>(),
                0,
                50), Times.Once);
        }
        finally { ClearContext(); }
    }

    /// <summary>H2 (E13): with a configured cap of 5, a query without paging reads and reports 5.</summary>
    [Fact]
    public async Task GetDataAsync_NoPaging_WithACapOfFive_ReadsFive()
    {
        ClearContext();
        SetBlocksCloud(false);
        try
        {
            var service = new QueryService(_repo.Object, Resolver(), Principals(), NullLogger<QueryService>.Instance, 5);
            var schema = Schema(fields: new() { Field("Name") });
            SetupRepo(new List<BsonDocument> { Doc("Alice", 30) }, 1);

            var result = await service.GetDataAsync(Context().Object, schema);

            result.PageNo.Should().Be(1);
            result.PageSize.Should().Be(5);
            _repo.Verify(r => r.GetItemsAsync(
                schema.CollectionName, It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument>(), 0, 5), Times.Once);
        }
        finally { ClearContext(); }
    }

    /// <summary>H10 (E10): each non-null paging field overrides input before the paging rules, so input's 0 is not used.</summary>
    [Fact]
    public async Task GetDataAsync_PagingOverridesInput_PerField()
    {
        ClearContext();
        SetBlocksCloud(false);
        try
        {
            var schema = Schema(fields: new() { Field("Name") });
            SetupRepo(new List<BsonDocument> { Doc("Alice", 30) }, 1);
            var input = new DynamicQueryInput { PageNo = 1, PageSize = 0 };

            var result = await _service.GetDataAsync(Context(input: input, paging: new PaginationInput { PageSize = 20 }).Object, schema);

            result.PageNo.Should().Be(1);
            result.PageSize.Should().Be(20);
            _repo.Verify(r => r.GetItemsAsync(
                schema.CollectionName, It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument>(), 0, 20), Times.Once);
        }
        finally { ClearContext(); }
    }

    /// <summary>
    /// C1 (E7), C2 (E6) through the adapter: the GraphQL error has the paging message and VALIDATION_ERROR, no
    /// validationErrors extension, and no repository call is made.
    /// </summary>
    [Theory]
    [InlineData(0, 10, "'pageNo' must be 1 or greater.")]
    [InlineData(0, null, "'pageNo' must be 1 or greater.")]
    [InlineData(1, -1, "'pageSize' must be 0 or greater.")]
    public async Task GetDataAsync_InvalidPaging_IsAValidationErrorWithoutARead(int? pageNo, int? pageSize, string message)
    {
        ClearContext();
        SetBlocksCloud(false);
        try
        {
            var schema = Schema(fields: new() { Field("Name") });
            SetupRepo(new List<BsonDocument> { Doc("Alice", 30) }, 1);

            var act = () => _service.GetDataAsync(Context(paging: new PaginationInput { PageNo = pageNo, PageSize = pageSize }).Object, schema);

            var error = (await act.Should().ThrowAsync<GraphQLException>()).Which.Errors.Should().ContainSingle().Subject;
            error.Code.Should().Be(GraphQlConstant.ValidationErrorErrorCode);
            error.Message.Should().Be(message);
            (error.Extensions ?? new Dictionary<string, object?>()).Should().NotContainKey("validationErrors");
            _repo.Verify(r => r.GetItemsAsync(
                It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>(), It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
            _repo.Verify(r => r.CountAsync(It.IsAny<string>(), It.IsAny<FilterDefinition<BsonDocument>>()), Times.Never);
        }
        finally { ClearContext(); }
    }

    [Theory]
    [InlineData(null, 1000)]
    [InlineData("0", 1000)]
    [InlineData("200", 200)]
    public async Task QueryService_FromTheContainer_ReadsTheMaxPageSizeSetting(string? setting, int expectedLimit)
    {
        ClearContext();
        SetBlocksCloud(false);
        try
        {
            var settings = new Dictionary<string, string?>();
            if (setting is not null)
                settings[QueryService.MaxPageSizeKey] = setting;
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
            services.AddSingleton(_repo.Object);
            services.AddSingleton(Resolver());
            services.AddSingleton(Principals());
            services.AddLogging();
            services.AddSingleton<IQueryService, QueryService>();
            var service = services.BuildServiceProvider().GetRequiredService<IQueryService>();

            var schema = Schema(fields: new() { Field("Name") });
            SetupRepo(new List<BsonDocument> { Doc("Alice", 30) }, 1);
            await service.GetDataAsync(Context(paging: new PaginationInput { PageNo = 1, PageSize = 5000 }).Object, schema);

            _repo.Verify(r => r.GetItemsAsync(
                schema.CollectionName,
                It.IsAny<FilterDefinition<BsonDocument>>(),
                It.IsAny<BsonDocument>(),
                It.IsAny<BsonDocument>(),
                0,
                expectedLimit), Times.Once);
        }
        finally { ClearContext(); }
    }

    [Fact]
    public async Task GetDataAsync_InvalidFilterJson_FallsBackToEmptyFilter()
    {
        ClearContext();
        SetBlocksCloud(true);
        try
        {
            var schema = Schema(fields: new() { Field("Name") });
            SetupRepo(new List<BsonDocument>(), 0);

            var input = new DynamicQueryInput { Filter = "not-json" };
            var result = await _service.GetDataAsync(Context(input: input).Object, schema);

            (await result.GetTotalCountAsync()).Should().Be(0);
            result.Items.Should().BeEmpty();
        }
        finally { ClearContext(); }
    }

    [Fact]
    public async Task GetDataAsync_WhereAndOrderObjects_AreConverted()
    {
        ClearContext();
        SetBlocksCloud(true);
        try
        {
            var schema = Schema(fields: new() { Field("Name"), Field("Age", "Int") });
            SetupRepo(new List<BsonDocument> { Doc("Alice", 30) }, 1);

            var where = new Dictionary<string, object?>
            {
                ["Name"] = new Dictionary<string, object?> { ["eq"] = "Alice" }
            };
            var order = new Dictionary<string, object?> { ["Age"] = "DESC" };

            var result = await _service.GetDataAsync(Context(where: where, order: order).Object, schema);

            result.Items.Should().HaveCount(1);
        }
        finally { ClearContext(); }
    }

    [Fact]
    public async Task GetDataAsync_CustomRls_NoPolicy_ThrowsUnauthorized()
    {
        ClearContext();
        SetBlocksCloud(false);
        try
        {
            var schema = Schema(read: SchemaAccessLevel.Custom, fields: new() { Field("Name") });

            var act = () => _service.GetDataAsync(Context().Object, schema);

            var ex = await act.Should().ThrowAsync<GraphQLException>();
            ex.Which.Errors[0].Code.Should().Be(GraphQlConstant.ForbiddenErrorCode);
        }
        finally { ClearContext(); }
    }

    [Fact]
    public async Task GetDataAsync_RepositoryThrows_LogsAndRethrows()
    {
        ClearContext();
        SetBlocksCloud(true);
        try
        {
            var schema = Schema(fields: new() { Field("Name") });
            _repo.Setup(r => r.GetItemsAsync(
                    It.IsAny<string>(),
                    It.IsAny<FilterDefinition<BsonDocument>>(),
                    It.IsAny<BsonDocument>(),
                    It.IsAny<BsonDocument>(),
                    It.IsAny<int>(),
                    It.IsAny<int>()))
                .ThrowsAsync(new InvalidOperationException("boom"));

            var act = () => _service.GetDataAsync(Context().Object, schema);

            await act.Should().ThrowAsync<InvalidOperationException>();
        }
        finally { ClearContext(); }
    }

    [Fact]
    public void EvaluateRlsPolicies_NonCustom_GrantsAccess()
    {
        ClearContext();
        SetBlocksCloud(false);
        try
        {
            var schema = Schema(read: SchemaAccessLevel.Public);
            var result = _service.EvaluateRlsPolicies(schema, PolicyOperation.READ);
            result.IsAccessGranted.Should().BeTrue();
        }
        finally { ClearContext(); }
    }

    [Fact]
    public void EvaluateRlsPolicies_CustomImpersonated_GrantsAccess()
    {
        ClearContext();
        SetContext(impersonated: true);
        try
        {
            var schema = Schema(read: SchemaAccessLevel.Custom);
            var result = _service.EvaluateRlsPolicies(schema, PolicyOperation.READ);
            result.IsAccessGranted.Should().BeTrue();
        }
        finally { ClearContext(); }
    }

    [Fact]
    public void EvaluateRlsPolicies_CustomFromRootTenantKeyWithoutImpersonation_DeniesAccess()
    {
        ClearContext();
        SetContext();
        SetBlocksCloud(true);
        try
        {
            var schema = Schema(read: SchemaAccessLevel.Custom);
            var result = _service.EvaluateRlsPolicies(schema, PolicyOperation.READ);
            result.IsAccessGranted.Should().BeFalse();
        }
        finally { ClearContext(); }
    }

    [Fact]
    public void EvaluateRlsPolicies_CustomNoPolicy_DeniesAccess()
    {
        ClearContext();
        SetBlocksCloud(false);
        try
        {
            var schema = Schema(read: SchemaAccessLevel.Custom);
            var result = _service.EvaluateRlsPolicies(schema, PolicyOperation.READ);
            result.IsAccessGranted.Should().BeFalse();
        }
        finally { ClearContext(); }
    }

    [Fact]
    public void EvaluateRlsPolicies_CustomWithPolicy_EvaluatesGroup()
    {
        ClearContext();
        SetBlocksCloud(false);
        try
        {
            var policy = Policy(PolicyType.RLS, PolicyOperation.READ, Array.Empty<string>(),
                Group(PolicyLogicalOperator.AND));
            var schema = Schema(read: SchemaAccessLevel.Custom, policies: new() { policy });

            var result = _service.EvaluateRlsPolicies(schema, PolicyOperation.READ);

            result.Should().NotBeNull();
        }
        finally { ClearContext(); }
    }
}
