using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Api.Composition.Data;
using Api.Controllers.Data;
using Blocks.Genesis;
using Blocks.Hosting.Routing;
using DataGateway.Rest;
using DataGateway.Rest.Batch;
using DataGateway.Rest.Errors;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Api.Tests.Data;

/// <summary>
/// <c>DataGatewayBatchController</c> as declared (data gateway batch spec §6.1): <c>POST gateway:batch</c> in the data
/// area, JSON only, the REST problem and size-limit filters, no endpoint policy; and the problem middleware and the
/// request-log name for the batch path (C11).
/// </summary>
public class DataGatewayBatchControllerTests
{
    private static readonly Type Controller = typeof(DataGatewayBatchController);

    private static IEnumerable<MethodInfo> Actions() =>
        Controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

    [Fact]
    public void Controller_IsPostGatewayBatch_InTheDataArea()
    {
        Controller.Namespace.Should().Be("Api.Controllers.Data");
        AreaRouteConvention.AreaFromNamespace(Controller.Namespace).Should().Be("data");
        Controller.GetCustomAttribute<RouteAttribute>()!.Template.Should().Be("gateway:batch");
        Controller.GetCustomAttribute<ApiControllerAttribute>().Should().NotBeNull();

        var action = Actions().Should().ContainSingle().Subject;
        var http = action.GetCustomAttributes<HttpMethodAttribute>().Should().ContainSingle().Subject;
        http.Should().BeOfType<HttpPostAttribute>();
        http.Template.Should().BeNull();
        action.GetCustomAttribute<ConsumesAttribute>()!.ContentTypes.Should().Equal("application/json");
        action.GetParameters().Should().ContainSingle(p => p.GetCustomAttribute<FromBodyAttribute>() != null && p.ParameterType == typeof(JsonElement));
    }

    [Fact]
    public void Controller_CarriesProblemAndSizeLimitFilters_AndNoEndpointPolicy()
    {
        Controller.GetCustomAttribute<RestProblemFilterAttribute>().Should().NotBeNull();
        Controller.GetCustomAttribute<RestRequestSizeLimitAttribute>().Should().NotBeNull();
        Controller.GetCustomAttribute<ProtectedEndPointAttribute>().Should().BeNull();
        Actions().Should().OnlyContain(a => a.GetCustomAttribute<ProtectedEndPointAttribute>() == null);
    }

    // ---- the problem middleware's REST paths ----

    [Theory]
    [InlineData("/api/data/gateway:batch", true)]
    [InlineData("/API/Data/Gateway:BATCH", true)]
    [InlineData("/api/data/gateway/E", true)]
    [InlineData("/api/data/gateway/E:deleteMany", true)]
    [InlineData("/api/data/gateway", false)]
    [InlineData("/api/data/gateway/", false)]
    [InlineData("/api/data/gateway:batch/", false)]
    [InlineData("/api/data/gateway:batchx", false)]
    [InlineData("/api/data/gateway:query", false)]
    [InlineData("/api/data/gatewayx", false)]
    [InlineData("/api/schemas", false)]
    public void IsRestRoute_MatchesTheBatchPathExactly_AndTheRestRoutesAsBefore(string path, bool matches)
    {
        RestUnsupportedMediaTypeMiddleware.IsRestRoute(new PathString(path)).Should().Be(matches);
    }

    [Theory]
    [InlineData("POST", "/api/data/gateway:batch")]
    [InlineData("GET", "/api/data/gateway:batch")]
    [InlineData("POST", "/api/data/gateway:Batch")]
    public void OperationFor_TheBatchPath_IsBatch(string method, string path)
    {
        RestRouteNames.OperationFor(method, path).Should().Be("batch");
        RestRouteNames.EntityFor(path).Should().BeNull();
    }

    [Fact]
    public void OperationFor_OtherPaths_AreNamedAsBefore()
    {
        RestRouteNames.OperationFor("POST", "/api/data/gateway:batchx").Should().Be("unknown");
        RestRouteNames.OperationFor("POST", "/api/data/gateway/E:batch").Should().Be("unknownE");
        RestRouteNames.OperationFor("POST", "/api/data/gateway/E:deleteMany").Should().Be("deleteManyE");
    }

    [Fact]
    public async Task WrongContentType_OnTheBatch_IsA415Problem_AndOneLogEntryNamedBatch()
    {
        using var activity = new Activity("rest-request").Start();
        var services = new ServiceCollection();
        services.AddSingleton(Options.Create(new RestLimits()));
        var http = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        http.Request.Method = "POST";
        http.Request.Path = "/api/data/gateway:batch";
        http.Response.Body = new MemoryStream();
        var middleware = new RestUnsupportedMediaTypeMiddleware(context =>
        {
            context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(http);

        http.Response.ContentType.Should().StartWith("application/problem+json");
        http.Response.Body.Position = 0;
        using var problem = await JsonDocument.ParseAsync(http.Response.Body);
        problem.RootElement.GetProperty("code").GetString().Should().Be("UNSUPPORTED_MEDIA_TYPE");

        var entry = activity.TagObjects.Where(t => t.Key == "GatewayOperation").Should().ContainSingle()
            .Which.Value.Should().BeOfType<Dictionary<string, object?>>().Subject;
        entry["Transport"].Should().Be("rest");
        entry["SchemaName"].Should().Be("batch");
        entry["EntityName"].Should().BeNull();
        entry["OperationType"].Should().Be("mutation");
        entry["FailureCode"].Should().Be("UNSUPPORTED_MEDIA_TYPE");
        entry["OperationQuery"].Should().Be("POST /api/data/gateway:batch");
    }

    // ---- what the controller writes ----

    [Theory]
    [InlineData(StatusCodes.Status404NotFound, "NOT_FOUND")]
    [InlineData(StatusCodes.Status500InternalServerError, "TRANSACTION_OUTCOME_UNKNOWN")]
    [InlineData(StatusCodes.Status207MultiStatus, null)]
    public async Task BatchAnswers_AreWrittenAsJson_WithTheirStatus(int status, string? code)
    {
        var body = new GatewayBatchResponse(Success: false, Atomic: true) { ErrorCode = code, Message = code is null ? null : "m" };
        var controller = new DataGatewayBatchController(new FixedBatchService(new RestResult(status, body)))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var result = await controller.Run(JsonDocument.Parse("{}").RootElement);

        var written = result.Should().BeOfType<ObjectResult>().Subject;
        written.StatusCode.Should().Be(status);
        written.ContentTypes.Should().Equal("application/json");
        written.Value.Should().BeSameAs(body);
    }

    [Fact]
    public async Task ProblemAnswers_AreWrittenAsProblems()
    {
        var problem = GatewayProblemMapper.Problem(new DefaultHttpContext(), 401, "AUTH_NOT_AUTHENTICATED", "no key");
        var controller = new DataGatewayBatchController(new FixedBatchService(problem))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var written = (ObjectResult)await controller.Run(JsonDocument.Parse("{}").RootElement);

        written.StatusCode.Should().Be(401);
        written.ContentTypes.Should().Equal("application/problem+json");
    }

    private sealed class FixedBatchService(RestResult result) : IGatewayBatchService
    {
        public Task<RestResult> RunAsync(HttpContext http, JsonElement body) => Task.FromResult(result);
    }
}

/// <summary>
/// The batch route over HTTP, through the same host as <see cref="DataGatewayRestRoutingTests"/> (the real controllers,
/// area convention, API prefix, SPA fallback and problem middleware, a stand-in for GraphQL at <c>/api/data/gateway</c>):
/// <c>/api/data/gateway:batch</c> reaches the batch controller, not GraphQL or a REST route, and every refusal of the
/// pipeline has the problem body (C11).
/// </summary>
[Collection("ContextSerial")]
public sealed class DataGatewayBatchRoutingTests(DataGatewayRestRoutingTests.Host host)
    : IClassFixture<DataGatewayRestRoutingTests.Host>
{
    private const string Path = "/api/data/gateway:batch";
    private const string Body = """{ "operations": [{ "op": "insert", "schema": "E", "input": {} }] }""";

    [Fact]
    public async Task Post_ReachesTheBatchService_NotGraphQlOrARestRoute()
    {
        host.Batch.Next = null;

        var response = await host.SendAsync("POST", Path, Body);

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        text.Should().Be("""{"call":"batch"}""");
        host.Batch.Calls.Should().ContainSingle().Which.Should().Be(Body);
        host.Service.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("GET", null)]
    [InlineData("PUT", "{}")]
    [InlineData("PATCH", "{}")]
    [InlineData("DELETE", null)]
    public async Task OtherMethods_Are405Problems(string method, string? body)
    {
        var response = await host.SendAsync(method, Path, body);

        var problem = await ShouldBeProblem(response, HttpStatusCode.MethodNotAllowed, "METHOD_NOT_ALLOWED");
        problem.GetProperty("detail").GetString().Should().Contain(method);
        response.Content.Headers.Allow.Should().Equal("POST");
        host.Batch.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task WrongContentType_Is415Problem_LoggedOnceAsBatch()
    {
        var entry = await host.LoggedAsync(async () =>
        {
            var response = await host.SendAsync("POST", Path, Body, contentType: "text/plain");
            await ShouldBeProblem(response, HttpStatusCode.UnsupportedMediaType, "UNSUPPORTED_MEDIA_TYPE");
            return response;
        }, Path);

        entry["Transport"].Should().Be("rest");
        entry["SchemaName"].Should().Be("batch");
        entry["FailureCode"].Should().Be("UNSUPPORTED_MEDIA_TYPE");
        host.Batch.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    public async Task InvalidJson_Is400ValidationProblem(string body)
    {
        var response = await host.SendAsync("POST", Path, body);

        await ShouldBeProblem(response, HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        host.Batch.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task BodyOverTheLimit_Is413Problem()
    {
        var oversized = "{\"x\":\"" + new string('a', (int)new RestLimits().MaxRequestBodyBytes) + "\"}";

        // Expect: 100-continue, so the server's 413 arrives before the client has to send the whole body.
        var response = await host.SendAsync("POST", Path, oversized, expectContinue: true);

        await ShouldBeProblem(response, HttpStatusCode.RequestEntityTooLarge, "PAYLOAD_TOO_LARGE");
        host.Batch.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(404, "NOT_FOUND")]
    [InlineData(500, "TRANSACTION_OUTCOME_UNKNOWN")]
    public async Task BatchFailures_AreAnsweredWithTheirStatus_AsJson(int status, string code)
    {
        host.Batch.Next = http => new RestResult(status, new GatewayBatchResponse(Success: false, Atomic: true)
        {
            ErrorCode = code,
            Message = "m",
            TraceId = "t",
        });

        try
        {
            var response = await host.SendAsync("POST", Path, Body);

            var text = await response.Content.ReadAsStringAsync();
            ((int)response.StatusCode).Should().Be(status, text);
            response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
            using var json = JsonDocument.Parse(text);
            json.RootElement.GetProperty("errorCode").GetString().Should().Be(code);
            json.RootElement.GetProperty("success").GetBoolean().Should().BeFalse();
            json.RootElement.TryGetProperty("results", out _).Should().BeFalse();
        }
        finally
        {
            host.Batch.Next = null;
        }
    }

    [Fact]
    public async Task GraphQL_StillAnswersAtTheGatewayRoot()
    {
        var response = await host.SendAsync("POST", "/api/data/gateway", """{"query":"{ __typename }"}""");

        (await response.Content.ReadAsStringAsync()).Should().Be(DataGatewayRestRoutingTests.Host.GraphQLAnswer);
        host.Batch.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AnEntityNamedBatch_IsStillARestRoute()
    {
        var response = await host.SendAsync("POST", "/api/data/gateway/batch", "{}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.Service.Calls.Should().Equal("insert batch");
        host.Batch.Calls.Should().BeEmpty();
    }

    private static async Task<JsonElement> ShouldBeProblem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, text);
        (response.Content.Headers.ContentType?.MediaType).Should().Be("application/problem+json", text);
        using var body = JsonDocument.Parse(text);
        body.RootElement.GetProperty("code").GetString().Should().Be(code);
        return body.RootElement.Clone();
    }
}
