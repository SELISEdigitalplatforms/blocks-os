using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Data;

/// <summary>
/// data keeps its old host's HTTP behaviour on <c>/api/data</c> (design §7.4): problem bodies under the REST routes,
/// the 10 MB REST body cap, and the 101 MiB upload that the 15 MB area form limit must not cut short.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DataPipelineTests(ApiFactory api)
{
    private const long UploadLimit = 105_906_176L;

    private static async Task<JsonElement> ReadProblemAsync(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    [Fact]
    public async Task Unknown_rest_route_is_a_404_problem_naming_the_public_paths()
    {
        using var client = api.CreateTenantClient();

        using var response = await client.GetAsync("/api/data/gateway/bad-name!");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var problem = await ReadProblemAsync(response);
        problem.GetProperty("code").GetString().Should().Be("NOT_FOUND");
        // Text sent to callers keeps the old public path, so bodies do not change.
        problem.GetProperty("detail").GetString().Should().Contain("/api/gateway/{entity}").And.NotContain("/api/data/gateway");
    }

    [Fact]
    public async Task Wrong_method_on_a_rest_route_is_a_405_problem_with_the_Allow_header()
    {
        using var client = api.CreateTenantClient();

        using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Patch, "/api/data/gateway/Item"));

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        (await ReadProblemAsync(response)).GetProperty("code").GetString().Should().Be("METHOD_NOT_ALLOWED");
        response.Content.Headers.Allow.Should().Contain("GET").And.Contain("POST");
    }

    [Fact]
    public async Task Rest_body_that_is_not_json_is_a_415_problem()
    {
        using var client = api.CreateTenantClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/data/gateway/Item")
        {
            Content = new StringContent("name=x", Encoding.UTF8, "text/plain"),
        };

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
        (await ReadProblemAsync(response)).GetProperty("code").GetString().Should().Be("UNSUPPORTED_MEDIA_TYPE");
    }

    [Fact]
    public void Rest_bodies_are_capped_at_ten_megabytes_on_the_rest_controller_only()
    {
        // Kestrel enforces the cap (the TestServer has no such limit), so this pins what the host hands Kestrel:
        // the REST limit option and the filter that applies it to the REST controller's actions.
        api.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<DataGateway.Rest.RestLimits>>()
            .Value.MaxRequestBodyBytes.Should().Be(10 * 1024 * 1024);

        var rest = api.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("api/data/gateway/", StringComparison.Ordinal)).ToList();
        rest.Should().NotBeEmpty();
        rest.Should().OnlyContain(e => e.Metadata.GetMetadata<ControllerActionDescriptor>()!.FilterDescriptors
            .Any(f => f.Filter.GetType().Name == "RestRequestSizeLimitAttribute"));
    }

    [Fact]
    public void Rest_size_filter_sets_the_ten_megabyte_cap_on_the_request()
    {
        var feature = new FakeMaxBodySize();
        var http = new DefaultHttpContext { RequestServices = api.Services };
        http.Features.Set<IHttpMaxRequestBodySizeFeature>(feature);
        var context = new Microsoft.AspNetCore.Mvc.Filters.ResourceExecutingContext(
            new ActionContext(http, new RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor()),
            [], []);

        new Api.Controllers.Data.RestRequestSizeLimitAttribute().OnResourceExecuting(context);

        feature.MaxRequestBodySize.Should().Be(10 * 1024 * 1024);
    }

    private sealed class FakeMaxBodySize : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly => false;

        public long? MaxRequestBodySize { get; set; }
    }

    [Fact]
    public void Upload_action_carries_the_101_MiB_limits()
    {
        var endpoint = api.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Single(e => e.Metadata.GetMetadata<ControllerActionDescriptor>() is { ActionName: "UploadFileToLocalStorage" }
                && e.RoutePattern.RawText == "api/data/files/UploadFileToLocalStorage");

        endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>()!.MaxRequestBodySize.Should().Be(UploadLimit);
        endpoint.Metadata.GetMetadata<RequestFormLimitsAttribute>()!.MultipartBodyLengthLimit.Should().Be(UploadLimit);
        (UploadLimit / (1024 * 1024)).Should().Be(101);
    }

    [Fact]
    public async Task Upload_above_the_15_MB_area_limit_is_not_cut_short_by_the_form_reader()
    {
        using var client = api.CreateTenantClient();
        using var content = new MultipartFormDataContent
        {
            { new StringContent("big.bin"), "Name" },
            { new ByteArrayContent(new byte[20 * 1024 * 1024]) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } }, "File", "big.bin" },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/data/files/UploadFileToLocalStorage") { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken());

        using var response = await client.SendAsync(request);

        var text = await response.Content.ReadAsStringAsync();
        text.Should().NotContain("Multipart body length limit", "the action's own limit replaces the area's");
        response.StatusCode.Should().NotBe(HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task Api_responses_carry_data_headers_and_keep_a_cache_control_a_controller_set()
    {
        using var client = api.CreateTenantClient();

        using var response = await client.GetAsync("/api/data/schemas");

        response.Headers.NonValidated["X-Content-Type-Options"].ToString().Should().Be("nosniff");
        response.Headers.NonValidated["X-Frame-Options"].ToString().Should().Be("DENY");
        response.Headers.NonValidated["Referrer-Policy"].ToString().Should().Be("strict-origin-when-cross-origin");
        response.Headers.NonValidated["Cache-Control"].ToString().Should().StartWith("no-store");
    }
}
