using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Api.Composition;
using Blocks.Hosting.Routing;
using Blocks.Hosting.Web;
using DataGateway.DomainService.Services;
using DataGateway.Rest;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Data;

/// <summary>The data area in the Api (Task 12): GraphQL and REST at <c>/api/data/gateway</c>, headers, secrets, tokens.</summary>
[Collection(ApiCollection.Name)]
public sealed class DataAreaTests(ApiFactory api)
{
    private static HttpRequestMessage Json(HttpMethod method, string path, string body, string? token = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    [Fact]
    public void Gateway_paths_are_the_area_prefix_for_parsing_and_the_public_one_for_callers()
    {
        GatewayPaths.Prefix.Should().Be("/api/data/gateway");
        GatewayPaths.PublicPrefix.Should().Be("/api/gateway");
    }

    [Fact]
    public async Task GraphQL_post_reaches_the_tenant_pipeline_with_the_blocks_key()
    {
        using var client = api.CreateTenantClient();
        using var request = Json(HttpMethod.Post, "/api/data/gateway", """{"query":"{ __typename }"}""");
        request.Headers.Add("x-blocks-key", api.TenantId);

        using var response = await client.SendAsync(request);

        var body = await response.Content.ReadAsStringAsync();
        // `{ __typename }` is not introspection, so an anonymous caller gets the tenant executor's answer. The
        // deprecation headers mark the gateway endpoint (neither the SPA nor the router answered).
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        response.Headers.Contains("Deprecation").Should().BeTrue(body);
        body.Should().Contain("__typename", "the GraphQL pipeline's own answer, not an error page");
    }

    [Fact]
    public async Task GraphQL_post_without_a_tenant_key_or_known_domain_is_rejected_by_tenant_validation()
    {
        using var client = api.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("http://unknown-tenant.test"),
            AllowAutoRedirect = false,
        });
        using var request = Json(HttpMethod.Post, "/api/data/gateway", """{"query":"{ __typename }"}""");

        using var response = await client.SendAsync(request);

        response.IsSuccessStatusCode.Should().BeFalse(await response.Content.ReadAsStringAsync());
        response.Headers.Contains("Deprecation").Should().BeFalse("the gateway pipeline never ran");
    }

    [Fact]
    public async Task GraphQL_answers_carry_the_deprecation_headers()
    {
        using var client = api.CreateTenantClient();
        using var request = Json(HttpMethod.Post, "/api/data/gateway", """{"query":"{ __typename }"}""");
        request.Headers.Add("x-blocks-key", api.TenantId);

        using var response = await client.SendAsync(request);

        response.Headers.NonValidated["Deprecation"].ToString().Should().Be("@" + DateTimeOffset.Parse("2026-01-01T00:00:00Z").ToUnixTimeSeconds());
        response.Headers.NonValidated["Sunset"].ToString().Should().Be(DateTimeOffset.Parse("2027-01-01T00:00:00Z").UtcDateTime.ToString("r", System.Globalization.CultureInfo.InvariantCulture));
        response.Headers.NonValidated["Link"].ToString().Should().Be("<https://docs.example.test/gateway-rest>; rel=\"deprecation\"");
    }

    [Fact]
    public async Task Rest_query_reaches_the_gateway_service_under_the_area_prefix()
    {
        using var client = api.CreateTenantClient();
        using var request = Json(HttpMethod.Post, "/api/data/gateway/NoSuchEntity:query", "{}", api.IssueJwt());
        request.Headers.Add("x-blocks-key", api.TenantId);

        using var response = await client.SendAsync(request);

        // The service (not the router) answered: an entity no schema has is its own 404 problem.
        response.StatusCode.Should().Be(HttpStatusCode.NotFound, await response.Content.ReadAsStringAsync());
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain("No REST route matches");
    }

    [Fact]
    public async Task Rest_paths_under_the_old_public_prefix_reach_the_same_service_through_the_legacy_rewrite()
    {
        // Phase 1's legacy rewrite sends /api/<path> to the one area that owns it: /api/gateway/... is data's.
        using var client = api.CreateTenantClient();
        using var viaOld = await client.PostAsync("/api/gateway/Item:query", new StringContent("{}", Encoding.UTF8, "application/json"));
        using var viaArea = await client.PostAsync("/api/data/gateway/Item:query", new StringContent("{}", Encoding.UTF8, "application/json"));

        viaOld.StatusCode.Should().Be(viaArea.StatusCode);
        viaOld.StatusCode.Should().NotBe(HttpStatusCode.NotFound);
        // Same problem (the trace id differs per request).
        string Code(string json) => JsonDocument.Parse(json).RootElement.GetProperty("code").GetString()!;
        Code(await viaOld.Content.ReadAsStringAsync()).Should().Be(Code(await viaArea.Content.ReadAsStringAsync()));
    }

    [Fact]
    public void Every_data_controller_lives_under_the_data_area()
    {
        var actions = api.Services.GetServices<EndpointDataSource>()
            .SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Select(e => e.Metadata.GetMetadata<ControllerActionDescriptor>())
            .Where(a => a is not null && a.ControllerTypeInfo.Namespace!.StartsWith("Api.Controllers.Data", StringComparison.Ordinal))
            .ToList();

        actions.Should().NotBeEmpty();
        actions.Select(a => AreaRouteConvention.AreaFromNamespace(a!.ControllerTypeInfo.Namespace)).Should().OnlyContain(a => a == Areas.Data);
        actions.Select(a => a!.AttributeRouteInfo!.Template).Should().OnlyContain(t => t!.StartsWith("api/data/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Request_context_middleware_runs_for_data_paths_only()
    {
        // A small host with only UseDataArea and a terminal that reports what the request context holds.
        var tenants = new Moq.Mock<Blocks.Genesis.ITenants>();
        using var host = await new HostBuilder()
            .ConfigureWebHost(web => web.UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddSingleton(tenants.Object);
                    services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
                    services.AddRouting();
                })
                .Configure(app =>
                {
                    app.UseDataArea();
                    app.Run(context => context.Response.WriteAsync(
                        DataGateway.DomainService.RequestContextAccessor.Current.RequestPath ?? string.Empty));
                }))
            .StartAsync();
        using var client = host.GetTestClient();

        (await client.GetStringAsync("/api/os/Version")).Should().BeEmpty("RequestContextMiddleware must not run for /api/os/*");
        (await client.GetStringAsync("/api/data/schemas")).Should().Be("/api/data/schemas");
    }

    [Fact]
    public void Cloud_build_secret_carries_the_chatgpt_values_on_the_registered_instance()
    {
        // Data's old Program set them on a second instance it never registered; the registered one is what services get.
        using var scope = api.Services.CreateScope();
        var secret = scope.ServiceProvider.GetRequiredService<ICloudBuildSecret>();

        secret.ChatGptEncryptedSecret.Should().Be("test-encrypted-secret");
        secret.ChatGptEncryptionKey.Should().Be("test-encryption-key");
        api.Services.GetServices<ICloudBuildSecret>().Should().ContainSingle("the vault is read once");
    }

    [Fact]
    public async Task Graphql_deprecated_since_runtime_token_is_filled()
    {
        var root = Path.Combine(Path.GetTempPath(), "data-token-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "runtime-config.js"), "window.x='__BLOCKS_GRAPHQL_DEPRECATED_SINCE__';");
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["DataGateway:GraphQL:DeprecatedSince"] = " 2026-01-01T00:00:00Z " })
                .Build();

            await RuntimeConfigRewriter.RewriteRuntimeConfigAsync(root, configuration, ApiStartup.ComputedRuntimeTokens);

            (await File.ReadAllTextAsync(Path.Combine(root, "runtime-config.js"))).Should().Be("window.x='2026-01-01T00:00:00Z';");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("DomainServices/DataGateway.DomainService/Middlewares/RequestContextMiddleware.cs")]
    [InlineData("DomainServices/DataGateway.DomainService/Authentication/DataGatewayTokenAuthenticator.cs")]
    [InlineData("Shared/DataGateway.GraphQL/Middlewares/SchemaAccessMiddlewareHelper.cs")]
    public void Request_path_code_writes_no_console_output(string file)
    {
        var source = File.ReadAllText(Path.Combine(RepoPaths.Server, "src", file));

        source.Should().NotContain("Console.WriteLine");
    }
}
