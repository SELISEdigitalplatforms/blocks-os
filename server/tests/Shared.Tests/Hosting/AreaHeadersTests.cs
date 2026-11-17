using System.Text.RegularExpressions;
using Blocks.Hosting.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;

namespace Shared.Tests.Hosting;

public sealed partial class AreaHeadersTests : IAsyncLifetime
{
    internal const string IndexTemplate =
        "<!doctype html><html><head><meta name=\"csp-nonce\" content=\"__CSP_STYLE_NONCE__\"></head><body>console</body></html>";

    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FrontendRuntime:BLOCKS_IAM_BASE_URL"] = "https://iam.example.test/path",
            ["FrontendRuntime:BLOCKS_LOGIC_BASE_URL"] = "https://logic.example.test",
            ["Csp:ExtraConnectSrc"] = "https://cdn.example.test",
        });
        _app = builder.Build();

        _app.UseConsoleSecurityHeaders();
        _app.UseAreaSecurityHeaders("os", AreaHeaderPolicy.OsOverwrite);
        _app.UseAreaSecurityHeaders("data", AreaHeaderPolicy.SetIfAbsent);
        _app.UseAreaSecurityHeaders("localization", AreaHeaderPolicy.SetIfAbsent);
        _app.UseAreaSecurityHeaders("logic", AreaHeaderPolicy.LogicApiMinimal);

        _app.MapGet("/api/os/x", () => "os");
        _app.MapGet("/api/data/cached", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "max-age=60";
            context.Response.Headers.ETag = "\"v1\"";
            return "data";
        });
        _app.MapGet("/api/data/plain", () => "data");
        _app.MapGet("/api/localization/uilm", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-cache";
            context.Response.Headers.ETag = "\"uilm\"";
            return "uilm";
        });
        _app.MapGet("/api/logic/fn/1", (HttpContext context) =>
        {
            context.Response.Headers.ContentSecurityPolicy = "sandbox";
            context.Response.Headers.CacheControl = "private, max-age=5";
            return "fn";
        });
        _app.MapGet("/api/logic/plain", () => "logic");
        _app.MapSpaFallback(IndexTemplate);

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    /// <summary>The header as sent (not re-serialized by HttpClient's typed parsing).</summary>
    internal static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.NonValidated.TryGetValues(name, out var values) ? string.Join(",", values)
        : response.Content.Headers.NonValidated.TryGetValues(name, out var contentValues) ? string.Join(",", contentValues)
        : null;

    [Fact]
    public async Task SetIfAbsent_keeps_the_response_cache_control_and_etag()
    {
        using var response = await _client.GetAsync("/api/data/cached");

        Header(response, "Cache-Control").Should().Be("max-age=60");
        Header(response, "ETag").Should().Be("\"v1\"");
        Header(response, "X-Content-Type-Options").Should().Be("nosniff");
        Header(response, "X-Frame-Options").Should().Be("DENY");
        Header(response, "Referrer-Policy").Should().Be("strict-origin-when-cross-origin");
    }

    [Fact]
    public async Task SetIfAbsent_sets_no_store_when_the_response_has_no_cache_control()
    {
        using var response = await _client.GetAsync("/api/data/plain");

        Header(response, "Cache-Control").Should().Be("no-store, no-cache, must-revalidate, max-age=0");
        Header(response, "Pragma").Should().Be("no-cache");
        Header(response, "Content-Security-Policy").Should().StartWith("default-src 'self';");
    }

    [Fact]
    public async Task SetIfAbsent_keeps_localization_uilm_etag_and_no_cache()
    {
        using var response = await _client.GetAsync("/api/localization/uilm");

        Header(response, "Cache-Control").Should().Be("no-cache");
        Header(response, "ETag").Should().Be("\"uilm\"");
    }

    [Fact]
    public async Task LogicApiMinimal_adds_only_nosniff_and_hsts_and_keeps_sandbox_csp()
    {
        using var response = await _client.GetAsync("/api/logic/fn/1");

        Header(response, "Content-Security-Policy").Should().Be("sandbox");
        Header(response, "Cache-Control").Should().Be("private, max-age=5");
        Header(response, "X-Content-Type-Options").Should().Be("nosniff");
        Header(response, "Strict-Transport-Security").Should().Be("max-age=31536000; includeSubDomains");
        Header(response, "X-Frame-Options").Should().BeNull();
        Header(response, "Referrer-Policy").Should().BeNull();
        Header(response, "Permissions-Policy").Should().BeNull();
    }

    [Fact]
    public async Task LogicApiMinimal_sets_no_cache_or_csp_of_its_own()
    {
        using var response = await _client.GetAsync("/api/logic/plain");

        Header(response, "Content-Security-Policy").Should().BeNull();
        Header(response, "Cache-Control").Should().BeNull();
        Header(response, "X-Content-Type-Options").Should().Be("nosniff");
    }

    [Fact]
    public async Task OsOverwrite_sets_deny_and_no_store_on_os_api()
    {
        using var response = await _client.GetAsync("/api/os/x");

        Header(response, "X-Frame-Options").Should().Be("DENY");
        Header(response, "Referrer-Policy").Should().Be("no-referrer");
        Header(response, "Cache-Control").Should().Be("no-store, no-cache, must-revalidate, max-age=0");
        Header(response, "Content-Security-Policy").Should().StartWith("default-src 'self';");
        Header(response, "Set-Cookie").Should().BeNull("API calls get a throwaway nonce and no seed cookie");
    }

    [Fact]
    public async Task Spa_path_gets_the_console_csp_with_the_same_nonce_as_the_html()
    {
        using var response = await _client.GetAsync("/app/project/1");
        var html = await response.Content.ReadAsStringAsync();

        var csp = Header(response, "Content-Security-Policy");
        csp.Should().Contain("connect-src 'self' https://cdn.example.test https://iam.example.test https://logic.example.test wss://logic.example.test;");
        csp.Should().Contain("frame-ancestors 'none';");
        csp.Should().NotContain("__CSP_STYLE_NONCE__");

        var nonce = NonceInPolicy().Match(csp!).Groups[1].Value;
        nonce.Should().NotBeEmpty();
        html.Should().Contain($"content=\"{nonce}\"");

        Header(response, "Referrer-Policy").Should().Be("no-referrer");
        Header(response, "Cache-Control").Should().Be("no-store, no-cache, must-revalidate, max-age=0");
        Header(response, "Set-Cookie").Should().Contain("__Host-csp-seed=");
    }

    [Fact]
    public async Task Same_browser_gets_the_same_nonce()
    {
        using var first = await _client.GetAsync("/app/a");
        var cookie = Header(first, "Set-Cookie")!.Split(';')[0];

        using var request = new HttpRequestMessage(HttpMethod.Get, "/app/b");
        request.Headers.Add("Cookie", cookie);
        using var second = await _client.SendAsync(request);

        Header(second, "Content-Security-Policy").Should().Be(Header(first, "Content-Security-Policy"));
    }

    [Fact]
    public void Unknown_area_is_refused()
    {
        var act = () => _app.UseAreaSecurityHeaders("iam", AreaHeaderPolicy.OsOverwrite);

        act.Should().Throw<ArgumentException>().WithMessage("*iam*");
    }

    [GeneratedRegex("'nonce-([^']+)'")]
    private static partial Regex NonceInPolicy();
}
