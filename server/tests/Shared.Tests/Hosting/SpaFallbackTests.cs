using System.Net;
using Blocks.Hosting.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;

namespace Shared.Tests.Hosting;

public sealed class SpaFallbackTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.UseConsoleSecurityHeaders();
        _app.MapSpaFallback(AreaHeadersTests.IndexTemplate);
        _app.MapGet("/api/data/known", () => "known");
        _app.MapGet("/app/known", () => "app endpoint");
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    [Theory]
    [InlineData("/app/project/1")]
    [InlineData("/app/project/abc/42/users")]
    [InlineData("/")]
    [InlineData("/index.html")]
    public async Task Console_routes_get_the_console_html(string path)
    {
        using var response = await _client.GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        body.Should().Contain("<body>console</body>").And.NotContain("__CSP_STYLE_NONCE__");
    }

    [Fact]
    public async Task Head_is_answered_like_get()
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, "/app/project/1");
        using var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("GET", "/api/data/nope")]
    [InlineData("GET", "/api/os/nope")]
    [InlineData("GET", "/api/Project/Get")]
    [InlineData("GET", "/API/logic/x")]
    [InlineData("GET", "/api")]
    [InlineData("POST", "/api/os/nope")]
    [InlineData("DELETE", "/api/monitor/nope")]
    public async Task Api_paths_never_get_the_console(string method, string path)
    {
        using var response = await _client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        body.Should().NotContain("console");
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task Other_methods_on_console_routes_never_get_html(string method)
    {
        using var response = await _client.SendAsync(new HttpRequestMessage(new HttpMethod(method), "/app/x"));
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().BeOneOf(HttpStatusCode.MethodNotAllowed, HttpStatusCode.NotFound);
        body.Should().NotContain("console");
    }

    [Theory]
    [InlineData("/.git/config")]
    [InlineData("/BitKeeper")]
    [InlineData("/appsettings.json")]
    [InlineData("/assets/missing.js")]
    [InlineData("/app/.env")]
    public async Task Probes_and_missing_files_get_404(string path)
    {
        using var response = await _client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Known_endpoints_still_answer()
    {
        (await _client.GetStringAsync("/api/data/known")).Should().Be("known");
        (await _client.GetStringAsync("/app/known")).Should().Be("app endpoint");
    }

    [Fact]
    public async Task Wrong_method_on_a_real_api_route_stays_405()
    {
        using var response = await _client.PostAsync("/api/data/known", null);

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task Fallback_page_keeps_the_seed_cookie_and_console_headers()
    {
        using var response = await _client.GetAsync("/app/project/1");

        AreaHeadersTests.Header(response, "Set-Cookie").Should().Contain("__Host-csp-seed=");
        AreaHeadersTests.Header(response, "X-Frame-Options").Should().Be("DENY");
    }
}
