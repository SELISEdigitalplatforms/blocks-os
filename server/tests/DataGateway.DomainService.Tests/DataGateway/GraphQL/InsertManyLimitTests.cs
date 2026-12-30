using System.Security.Claims;
using Blocks.Genesis;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Resolvers;
using DataGateway.DomainService.Services;
using DataGateway.Rest;
using FluentAssertions;
using HotChocolate;
using HotChocolate.Execution;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using Moq;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.GraphQL;

/// <summary>
/// A GraphQL <c>insertMany</c> takes at most <see cref="RestLimits.MaxBulkItems"/> records, the limit and setting REST
/// uses. Run through a real executor with the real <see cref="MutationService"/> built by the container; only the
/// repository is mocked.
/// </summary>
[Collection("ContextSerial")]
public sealed class InsertManyLimitTests : IDisposable
{
    private const string Tenant = "tenant-1";
    private const string Mutation = "mutation($input: [PersonInsertInput]) { insertManyPerson(input: $input) { acknowledged totalImpactedData } }";

    private readonly Mock<IGqlDbRepository> _repository = new();
    private readonly Mock<IDataChangeEventPublisher> _publisher = new();
    private List<BsonDocument>? _written;

    public InsertManyLimitTests()
    {
        SetContext(tenantId: Tenant);
        RequestContextAccessor.Current = new RequestContext { TenantId = Tenant, BlocksKey = Tenant };
        _repository.Setup(r => r.InsertManyAsync("Persons", It.IsAny<List<BsonDocument>>()))
            .Callback((string _, List<BsonDocument> documents) => _written = documents)
            .ReturnsAsync((string _, List<BsonDocument> documents) =>
                new BulkActionResponse { Acknowledged = true, TotalImpactedData = documents.Count });
    }

    public void Dispose() => ClearContext();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OverTheDefaultLimit_IsRefused_AndNothingIsWritten(bool asVariable)
    {
        var executor = await ExecutorAsync();

        var result = await InsertManyAsync(executor, 1001, asVariable);

        ShouldBeRefused(result, "The input has 1001 records; at most 1000 are accepted.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExactlyTheDefaultLimit_IsWritten(bool asVariable)
    {
        var executor = await ExecutorAsync();

        var result = await InsertManyAsync(executor, 1000, asVariable);

        result.Errors.Should().BeNullOrEmpty();
        _written.Should().HaveCount(1000);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheConfiguredRestLimit_IsTheOneUsed(bool asVariable)
    {
        var executor = await ExecutorAsync(maxBulkItems: 2);

        ShouldBeRefused(await InsertManyAsync(executor, 3, asVariable), "The input has 3 records; at most 2 are accepted.");

        (await InsertManyAsync(executor, 2, asVariable)).Errors.Should().BeNullOrEmpty();
        _written.Should().HaveCount(2);
    }

    /// <summary>Each of these records is refused on its own (an incomplete GeoJson value), so the limit error shows none was parsed.</summary>
    [Fact]
    public async Task OverTheLimit_NoRecordIsParsed()
    {
        const string invalid = "{ Name: \"Ann\", Location: { type: \"Point\" } }";
        var executor = await ExecutorAsync(maxBulkItems: 1);

        var one = await ExecuteAsync(executor, $"mutation {{ insertManyPerson(input: [{invalid}]) {{ acknowledged }} }}");
        one.Errors.Should().ContainSingle().Which.Code.Should().NotBe(GraphQlConstant.ValidationErrorErrorCode);

        var two = await ExecuteAsync(executor, $"mutation {{ insertManyPerson(input: [{invalid}, {invalid}]) {{ acknowledged }} }}");
        ShouldBeRefused(two, "The input has 2 records; at most 1 are accepted.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEmptyList_IsAcknowledged_AndNothingIsWritten(bool asVariable)
    {
        var executor = await ExecutorAsync(maxBulkItems: 1);

        var result = await InsertManyAsync(executor, 0, asVariable);

        result.Errors.Should().BeNullOrEmpty();
        var response = (IReadOnlyDictionary<string, object?>)result.Data!["insertManyPerson"]!;
        response["acknowledged"].Should().Be(true);
        response["totalImpactedData"].Should().Be(0L);
        _repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task NotSignedIn_AndOverTheLimit_GetsTheAccessError()
    {
        var executor = await ExecutorAsync(SchemaAccessLevel.User, maxBulkItems: 1, signedIn: false);

        var result = await InsertManyAsync(executor, 2, asVariable: false);

        var error = result.Errors.Should().ContainSingle().Which;
        error.Code.Should().Be(GraphQlConstant.UnauthorizedErrorCode);
        error.Message.Should().Be("User is not authenticated.");
        _repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RefusedByTheRowRules_AndOverTheLimit_GetsTheAccessError()
    {
        // Custom access without a rule that lets the caller write.
        var executor = await ExecutorAsync(SchemaAccessLevel.Custom, maxBulkItems: 1);

        var result = await InsertManyAsync(executor, 2, asVariable: false);

        result.Errors.Should().ContainSingle().Which.Code.Should().Be(GraphQlConstant.ForbiddenErrorCode);
        _repository.VerifyNoOtherCalls();
    }

    private void ShouldBeRefused(IOperationResult result, string message)
    {
        var error = result.Errors.Should().ContainSingle().Which;
        error.Code.Should().Be(GraphQlConstant.ValidationErrorErrorCode);
        error.Message.Should().Be(message);
        // No write, and none of the reads the per-record checks make (Name is unique).
        _repository.VerifyNoOtherCalls();
        _publisher.VerifyNoOtherCalls();
    }

    private static Task<IOperationResult> InsertManyAsync(IRequestExecutor executor, int count, bool asVariable)
    {
        if (!asVariable)
        {
            var records = string.Join(", ", Enumerable.Range(0, count).Select(i => $"{{ Name: \"n{i}\" }}"));
            return ExecuteAsync(executor, $"mutation {{ insertManyPerson(input: [{records}]) {{ acknowledged totalImpactedData }} }}");
        }

        var input = Enumerable.Range(0, count).Select(i => (object?)new Dictionary<string, object?> { ["Name"] = $"n{i}" }).ToList();
        return ExecuteAsync(executor, Mutation, new Dictionary<string, object?> { ["input"] = input });
    }

    private static async Task<IOperationResult> ExecuteAsync(IRequestExecutor executor, string document, Dictionary<string, object?>? variables = null)
    {
        var request = OperationRequestBuilder.New().SetDocument(document);
        if (variables is not null)
            request.SetVariableValues(variables);
        return (IOperationResult)await executor.ExecuteAsync(request.Build());
    }

    private async Task<IRequestExecutor> ExecutorAsync(
        SchemaAccessLevel write = SchemaAccessLevel.Public, int? maxBulkItems = null, bool signedIn = true)
    {
        var settings = new Dictionary<string, string?>();
        if (maxBulkItems is not null)
            settings["DataGateway:Rest:MaxBulkItems"] = $"{maxBulkItems}";

        var http = new DefaultHttpContext();
        http.Request.Headers["x-blocks-key"] = Tenant;
        if (signedIn)
        {
            http.Request.Headers.Authorization = "Bearer test-token";
            http.User = new ClaimsPrincipal(new ClaimsIdentity([], "Bearer"));
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataGatewayRest(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        services.AddSingleton(Mock.Of<IHttpContextAccessor>(a => a.HttpContext == http));
        services.AddSingleton(_repository.Object);
        services.AddSingleton(_publisher.Object);
        services.AddSingleton<IDataAccessPolicyResolutionService>(Resolver());
        services.AddSingleton(Principals());
        services.AddSingleton<IMutationService, MutationService>();
        services.AddGraphQLServer().ConfigureSchema((provider, builder) =>
            new GraphqlSchemaBuilder(
                new SchemaResolver(provider.GetRequiredService<IMutationService>(), Mock.Of<IQueryService>()),
                Mock.Of<IDbRepository>(),
                NullLogger<GraphqlSchemaBuilder>.Instance).BuildSchema("", Source(write), builder));
        return await services.BuildServiceProvider().GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
    }

    private static SchemaSource Source(SchemaAccessLevel write) => new()
    {
        SchemaDefinitions =
        [
            new SchemaDefinition
            {
                ItemId = "person",
                SchemaName = "Person",
                CollectionName = "Persons",
                SchemaType = SchemaType.Entity,
                WriteAccessLevel = write,
                Fields =
                [
                    new FieldDefinition { Name = "Name", Type = "String", IsUniqueData = true },
                    new FieldDefinition { Name = "Location", Type = "GeoJson" },
                ],
            },
        ],
    };
}
