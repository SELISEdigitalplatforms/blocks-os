using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Api.Controllers.Data;
using Blocks.DataAccess;
using Blocks.Genesis;
using Blocks.Genesis.DataAccess;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using Blocks.Hosting.Routing;
using DataGateway.DomainService.Authentication;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.GraphQL;
using DataGateway.DomainService.Middlewares;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using DataGateway.Rest;
using DataGateway.Rest.Entities;
using FluentAssertions;
using HotChocolate.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;

namespace Api.Tests.Data;

/// <summary>
/// The rate limit on the data gateway, over HTTP: the real controllers, services, GraphQL endpoint and Genesis's
/// <see cref="UserRateLimit"/>, with <see cref="UserRateLimitMiddleware"/> in the pipeline as in the Api, so a request
/// counted twice would show. Only the counter, the token check and the stores are stand-ins.
/// </summary>
[Collection("ContextSerial")]
public sealed class GatewayRateLimitTests
{
    private const string GraphQL = "graphql";
    private const string Rest = "rest";
    private const string Batch = "batch";
    private const string User = "user:u1";
    private const string Client = "client:c1";

    private const string UserKey = "ratelimit:os-test:" + Host.Tenant + ":user:u1";
    private const string ClientKey = "ratelimit:os-test:" + Host.Tenant + ":client:c1";
    private const string AnonymousKey = "ratelimit:os-test:" + Host.Tenant + ":anonymous:gateway";

    private static readonly RateLimitRule AnonymousDefault = new(6000, 60, 0);

    public static TheoryData<string, string?, string, string> Callers()
    {
        var data = new TheoryData<string, string?, string, string>();
        foreach (var transport in new[] { GraphQL, Rest, Batch })
        {
            data.Add(transport, User, UserKey, "\"user\";q=7;w=1");
            data.Add(transport, Client, ClientKey, "\"client\";q=7;w=1");
            data.Add(transport, null, AnonymousKey, "\"anonymous\";q=6000;w=60");
        }
        return data;
    }

    // ---- allowed ----

    [Theory]
    [MemberData(nameof(Callers))]
    public async Task Allowed_RunsOnce_CountsOnce_AndCarriesTheRateLimitHeaders(string transport, string? caller, string key, string policy)
    {
        await using var host = await Host.StartAsync();

        using var response = await host.SendAsync(transport, caller);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        host.Limiter.Counted.Should().ContainSingle().Which.Key.Should().Be(key);
        host.Limiter.Counted.Single().Rule.Should().Be(caller is null ? AnonymousDefault : null, "a signed-in caller has the service's own limit");
        Header(response, "RateLimit-Policy").Should().Be(policy);
        Header(response, "RateLimit").Should().EndWith("\";r=3;t=2");
        response.Headers.Contains("Retry-After").Should().BeFalse();
    }

    [Fact]
    public async Task ABatchOfManyOperations_IsOneCount()
    {
        await using var host = await Host.StartAsync();
        var operations = string.Join(',', Enumerable.Repeat("""{"op":"insert","schema":"Person","input":{"Name":"a"}}""", 20));

        using var response = await host.SendAsync(HttpMethod.Post, "/api/data/gateway:batch", $$"""{"atomic":false,"operations":[{{operations}}]}""", User);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        host.Engine.Verify(e => e.InsertAsync(It.IsAny<EntityModel>(), It.IsAny<InsertCommand>()), Times.Exactly(20));
        host.Limiter.Counted.Should().ContainSingle();
    }

    /// <summary>An error answer from past the check was counted, so it carries the headers too.</summary>
    [Theory]
    [InlineData("GET", "/api/data/gateway/Nope", null, User, 404)]
    [InlineData("GET", "/api/data/gateway/Nope", null, null, 401)]
    [InlineData("GET", "/api/data/gateway/Person/bad%20id", null, User, 400)]
    [InlineData("POST", "/api/data/gateway/Person:query", """{"nope":1}""", null, 400)]
    [InlineData("POST", "/api/data/gateway:batch", """{"operations":[]}""", User, 400)]
    [InlineData("POST", "/api/data/gateway:batch", """{"operations":[{"op":"insert","schema":"Nope","input":{"A":1}}]}""", User, 404)]
    [InlineData("POST", "/api/data/gateway", """{"query":"{ nope }"}""", User, 0)]
    [InlineData("POST", "/api/data/gateway", """{"query":"{ __schema { queryType { name } } }"}""", null, 401)]
    [InlineData("POST", "/api/data/schema-exchange/import-data", "{}", null, 401)]
    public async Task AnErrorAnswer_IsCountedOnce_AndCarriesTheRateLimitHeaders(string method, string path, string? body, string? caller, int status)
    {
        await using var host = await Host.StartAsync();

        using var response = await host.SendAsync(new HttpMethod(method), path, body, caller);

        // GraphQL chooses the status of its own errors (0 here).
        if (status != 0)
            ((int)response.StatusCode).Should().Be(status, await response.Content.ReadAsStringAsync());
        host.Limiter.Counted.Should().ContainSingle();
        response.Headers.Contains("RateLimit-Policy").Should().BeTrue();
        response.Headers.Contains("RateLimit").Should().BeTrue();
    }

    // ---- refused ----

    [Theory]
    [MemberData(nameof(Callers))]
    public async Task Refused_Is429WithTheHeaders_AndDoesNoSchemaOrDataWork(string transport, string? caller, string key, string policy)
    {
        await using var host = await Host.StartAsync();
        host.Limiter.Refuse = true;

        using var response = await host.SendAsync(transport, caller);

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        host.Limiter.Counted.Should().ContainSingle().Which.Key.Should().Be(key);
        Header(response, "RateLimit-Policy").Should().Be(policy);
        Header(response, "RateLimit").Should().EndWith("\";r=0;t=2");
        // A signed-in caller waits out Genesis's cooldown; anonymous callers only the rest of the window.
        Header(response, "Retry-After").Should().Be(caller is null ? "2" : "30");
        host.ShouldHaveDoneNoWork();
    }

    [Theory]
    [InlineData(Rest)]
    [InlineData(Batch)]
    public async Task Refused_RestAndBatch_AnswerTheGatewaysOwnProblem(string transport)
    {
        await using var host = await Host.StartAsync();
        host.Limiter.Refuse = true;

        using var response = await host.SendAsync(transport, User);

        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        problem.GetProperty("type").GetString().Should().Be("about:blank");
        problem.GetProperty("title").GetString().Should().Be("Too Many Requests");
        problem.GetProperty("status").GetInt32().Should().Be(429);
        problem.GetProperty("code").GetString().Should().Be("RATE_LIMITED");
        problem.GetProperty("detail").GetString().Should().Contain("Retry-After");
        problem.TryGetProperty("errors", out _).Should().BeFalse();
        problem.TryGetProperty("traceId", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Refused_GraphQL_AnswersGenesissRefusal()
    {
        await using var host = await Host.StartAsync();
        host.Limiter.Refuse = true;

        using var response = await host.SendAsync(GraphQL, null);

        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        problem.GetProperty("title").GetString().Should().Be(UserRateLimitMiddleware.RejectionTitle);
        problem.GetProperty("status").GetInt32().Should().Be(429);
    }

    [Theory]
    [InlineData(User)]
    [InlineData(null)]
    public async Task Refused_Import_Is429InItsOwnShape_NotA401(string? caller)
    {
        await using var host = await Host.StartAsync();
        host.Limiter.Refuse = true;

        using var response = await host.SendAsync(HttpMethod.Post, "/api/data/schema-exchange/import-data", "{}", caller);

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        response.Headers.Contains("Retry-After").Should().BeTrue();
        host.Limiter.Counted.Should().ContainSingle();
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        body.GetProperty("isSuccess").GetBoolean().Should().BeFalse();
        body.GetProperty("message").GetString().Should().Be("RATE_LIMITED");
        host.ShouldHaveDoneNoWork();
    }

    // ---- settings ----

    [Theory]
    [InlineData(GraphQL, User)]
    [InlineData(GraphQL, null)]
    [InlineData(Rest, User)]
    [InlineData(Rest, null)]
    [InlineData(Batch, User)]
    [InlineData(Batch, null)]
    public async Task Disabled_NothingIsCounted(string transport, string? caller)
    {
        await using var host = await Host.StartAsync(("DataGateway:RateLimits:Enabled", "false"));
        host.Limiter.Refuse = true;

        using var response = await host.SendAsync(transport, caller);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        host.Limiter.Counted.Should().BeEmpty();
        response.Headers.Contains("RateLimit").Should().BeFalse();
    }

    [Theory]
    [InlineData(GraphQL)]
    [InlineData(Rest)]
    [InlineData(Batch)]
    public async Task AnonymousPerMinuteZero_LimitsSignedInCallersOnly(string transport)
    {
        await using var host = await Host.StartAsync(("DataGateway:RateLimits:AnonymousPerMinute", "0"));
        host.Limiter.Refuse = true;

        using var anonymous = await host.SendAsync(transport, null);
        host.Limiter.Counted.Should().BeEmpty();
        using var signedIn = await host.SendAsync(transport, User);

        anonymous.StatusCode.Should().Be(HttpStatusCode.OK, await anonymous.Content.ReadAsStringAsync());
        signedIn.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task AnonymousPerMinute_IsTheAnonymousLimit()
    {
        await using var host = await Host.StartAsync(("DataGateway:RateLimits:AnonymousPerMinute", "42"));

        using var response = await host.SendAsync(Rest, null);

        host.Limiter.Counted.Should().ContainSingle().Which.Rule.Should().Be(new RateLimitRule(42, 60, 0));
    }

    [Fact]
    public async Task TheCounterCannotDecide_TheRequestRuns()
    {
        await using var host = await Host.StartAsync();
        host.Limiter.Undecided = true;

        foreach (var transport in new[] { GraphQL, Rest, Batch })
        {
            using var response = await host.SendAsync(transport, User);
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        }
    }

    // ---- the documented answers ----

    [Theory]
    [InlineData(typeof(DataGatewayController), null)]
    [InlineData(typeof(DataGatewayBatchController), null)]
    [InlineData(typeof(SchemaExchangeController), nameof(SchemaExchangeController.ImportData))]
    public void The429_IsDocumented(Type controller, string? action)
    {
        var source = action is null ? (System.Reflection.MemberInfo)controller : controller.GetMethod(action)!;

        source.GetCustomAttributes(typeof(ProducesResponseTypeAttribute), inherit: false).Cast<ProducesResponseTypeAttribute>()
            .Should().ContainSingle(a => a.StatusCode == StatusCodes.Status429TooManyRequests);
    }

    private static string Header(HttpResponseMessage response, string name) => response.Headers.NonValidated[name].ToString();

    /// <summary>Records what is counted, and answers every count alike.</summary>
    private sealed class FakeLimiter : IUserRateLimiter
    {
        public ConcurrentQueue<(string Key, RateLimitRule? Rule)> Counted { get; } = new();

        public bool Refuse { get; set; }

        public bool Undecided { get; set; }

        public Task<RateLimitDecision?> TryAcquireAsync(string key, CancellationToken cancellationToken = default) => Count(key, null);

        public Task<RateLimitDecision?> TryAcquireAsync(string key, RateLimitRule rule, CancellationToken cancellationToken = default) => Count(key, rule);

        private Task<RateLimitDecision?> Count(string key, RateLimitRule? rule)
        {
            Counted.Enqueue((key, rule));
            return Task.FromResult<RateLimitDecision?>(Undecided ? null : new RateLimitDecision(!Refuse, Refuse ? 0 : 3, 2));
        }
    }

    /// <summary>Runs a batch's work; nothing here needs a transaction.</summary>
    private sealed class PassThroughTransactions : IGatewayTransactions
    {
        public Task<AtomicBatchSupport> CheckAtomicSupportAsync(CancellationToken cancellationToken) => Task.FromResult(AtomicBatchSupport.Available);

        public Task<T> RunPinnedAsync<T>(Func<Task<T>> work) => work();

        public Task<T> RunAtomicAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken) => work(cancellationToken);
    }

    private sealed class Host : IAsyncDisposable
    {
        public const string Tenant = "RateLimitTenant";

        private readonly Mock<IEntityModelProvider> _models = new();
        private WebApplication _app = null!;
        private HttpClient _client = null!;
        private int _graphQLResolved;

        public FakeLimiter Limiter { get; } = new();

        public Mock<IGatewayDataEngine> Engine { get; } = new();

        public static async Task<Host> StartAsync(params (string Key, string Value)[] settings)
        {
            var host = new Host();
            await host.StartCoreAsync(settings);
            return host;
        }

        private async Task StartCoreAsync((string Key, string Value)[] settings)
        {
            var schema = new SchemaDefinitionExtended
            {
                SchemaName = "Person",
                CollectionName = "Persons",
                SchemaType = SchemaType.Entity,
                ReadAccessLevel = SchemaAccessLevel.Public,
                WriteAccessLevel = SchemaAccessLevel.Public,
                EditAccessLevel = SchemaAccessLevel.Public,
                DeleteAccessLevel = SchemaAccessLevel.Public,
                Fields = [new FieldDefinitionResponse { Name = "Name", Type = "String", Fields = [] }],
                Policies = [],
            };
            _models.Setup(m => m.GetAsync(Tenant, "Person")).ReturnsAsync(new EntityModel(schema, null));
            Engine.Setup(e => e.QueryAsync(It.IsAny<EntityModel>(), It.IsAny<QueryCommand>()))
                .ReturnsAsync(new QueryResponse<Dictionary<string, object>> { PageNo = 1, PageSize = 10 });
            Engine.Setup(e => e.InsertAsync(It.IsAny<EntityModel>(), It.IsAny<InsertCommand>()))
                .ReturnsAsync(new ActionResponse { Acknowledged = true, ItemId = "i1", TotalImpactedData = 1 });

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value))).Build();
            var services = builder.Services;

            services.AddControllers().AddApplicationPart(typeof(DataGatewayController).Assembly);
            services.Configure<MvcOptions>(options => options.Conventions.Insert(0, new DataGatewayRestRoutingTests.Host.ApiPrefixConvention()));
            services.AddAreaRouteConvention();
            services.Configure<RouteOptions>(options =>
                options.ConstraintMap[SchemaNameRouteConstraint.Name] = typeof(SchemaNameRouteConstraint));

            // The gateway as the Api registers it, over stand-in stores.
            services.AddDataGatewayRest(configuration);
            services.AddDataGatewayRateLimit(configuration);
            services.Replace(ServiceDescriptor.Singleton(_models.Object));
            services.AddSingleton(Engine.Object);
            services.AddSingleton<IGatewayTransactions, PassThroughTransactions>();
            services.AddSingleton<IDataAccessPolicyResolutionService>(new DataAccessPolicyResolutionService(new SchemaPolicySource()));
            services.AddSingleton(Mock.Of<IAccessPrincipalAccessor>(a => a.Current == BlocksContextPrincipalAccessor.For(null)));
            services.AddSingleton(Mock.Of<ITenants>());
            services.AddSingleton(Mock.Of<IDataImportFileReader>());
            services.AddSingleton(Mock.Of<IMessageClient>());
            services.AddSingleton(Mock.Of<ISchemaExportService>());
            services.AddSingleton(Mock.Of<ISchemaImportService>());
            services.AddSingleton(Authenticator());

            services.AddGraphQLServer(Tenant).AddQueryType(query => query.Name("Query").Field("ping").Type<StringType>().Resolve(_ =>
            {
                Interlocked.Increment(ref _graphQLResolved);
                return "pong";
            }));
            services.AddSingleton<DataGatewayPipelineDispatcher>();
            services.AddSingleton(Mock.Of<ISchemaVersionStore>());
            services.AddSingleton<BuiltSchemaVersions>();
            services.AddSingleton(provider => new SchemaVersionTracker(
                provider.GetRequiredService<ISchemaVersionStore>(), provider.GetRequiredService<BuiltSchemaVersions>(), provider,
                configuration, provider.GetRequiredService<ILogger<SchemaVersionTracker>>()));

            services.AddSingleton<IUserRateLimiter>(Limiter);
            services.AddSingleton(new UserRateLimitSettings(7, "test", "os-test"));

            _app = builder.Build();
            _app.UseRouting();
            _app.UseAuthorization();
            _app.UseMiddleware<UserRateLimitMiddleware>();
            _app.UseMiddleware<RequestContextMiddleware>();
            _app.MapControllers();
            _app.MapDataGatewayGraphQL(GatewayPaths.Prefix);
            await _app.StartAsync();
            _client = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
        }

        /// <summary>Accepts <c>Bearer {user|client}:{id}</c> as a valid token of that caller.</summary>
        private static DataGatewayTokenAuthenticator Authenticator()
        {
            var authenticator = new Mock<DataGatewayTokenAuthenticator>(
                Mock.Of<ITenants>(), Mock.Of<ICacheClient>(), Mock.Of<IHttpClientFactory>(), Mock.Of<IDbRepository>());
            authenticator.Setup(a => a.GetPrincipalFromTokenAsync(It.IsAny<HttpRequest>(), It.IsAny<string>()))
                .ReturnsAsync((HttpRequest request, string tenantId) =>
                {
                    var parts = request.Headers.Authorization.ToString().Replace("Bearer ", string.Empty, StringComparison.Ordinal).Split(':');
                    return parts.Length != 2
                        ? null
                        : new ClaimsPrincipal(new ClaimsIdentity(
                        [
                            new Claim(BlocksContext.TENANT_ID_CLAIM, tenantId),
                            new Claim(parts[0] == "user" ? BlocksContext.USER_ID_CLAIM : BlocksContext.CLIENT_ID_CLAIM, parts[1]),
                        ], "Bearer"));
                });
            return authenticator.Object;
        }

        /// <summary>One valid request of the transport, which reads or writes one entity (or asks GraphQL for one field).</summary>
        public Task<HttpResponseMessage> SendAsync(string transport, string? caller) => transport switch
        {
            GraphQL => SendAsync(HttpMethod.Post, "/api/data/gateway", """{"query":"{ ping }"}""", caller),
            Rest => SendAsync(HttpMethod.Get, "/api/data/gateway/Person", null, caller),
            _ => SendAsync(HttpMethod.Post, "/api/data/gateway:batch",
                """{"atomic":false,"operations":[{"op":"insert","schema":"Person","input":{"Name":"a"}}]}""", caller),
        };

        public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? body, string? caller)
        {
            var request = new HttpRequestMessage(method, path);
            request.Headers.Add("x-blocks-key", Tenant);
            if (caller is not null)
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + caller);
            if (body is not null)
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            return _client.SendAsync(request);
        }

        public void ShouldHaveDoneNoWork()
        {
            _models.VerifyNoOtherCalls();
            Engine.VerifyNoOtherCalls();
            _graphQLResolved.Should().Be(0);
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.DisposeAsync();
        }
    }
}
