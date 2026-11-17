// Moved from import/blocks-monitor/server/XUnitTest/Api/Middleware/SecurityHeadersMiddlewareTests.cs (cut-off a01fd4f6).
// monitor's SecurityHeadersMiddleware is Blocks.Hosting's AreaHeaderPolicy.SetIfAbsent on /api/monitor now, and the
// console paths get the one console's headers (design 7.4, 7.5). The class has no public Apply/InvokeAsync any more,
// so the four tests run through the merged Api with the same expectations.
using Blocks.Hosting.Web;
using FluentAssertions;

namespace Api.Tests.Hosting.Monitor;

[Collection(ApiCollection.Name)]
public class MonitorSecurityHeadersMiddlewareTests(ApiFactory api)
{
    private const string MonitorPath = "/api/monitor/Health/Ping/security-headers-probe";

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.NonValidated.TryGetValues(name, out var h) ? h.ToString()
        : response.Content.Headers.NonValidated.TryGetValues(name, out var c) ? c.ToString() : string.Empty;

    private static HttpRequestMessage WithSeed(string path, string seed)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", $"{StyleNonce.SeedCookieName}={seed}");
        return request;
    }

    [Fact]
    public async Task Apply_sets_browser_security_headers()
    {
        using var client = api.CreateTenantClient();

        using var response = await client.GetAsync(MonitorPath);

        Header(response, "X-Content-Type-Options").Should().Be("nosniff");
        Header(response, "X-Frame-Options").Should().Be("DENY");
        Header(response, "Strict-Transport-Security").Should().Contain("max-age=31536000");
        Header(response, "Content-Security-Policy").Should().StartWith("default-src 'self';");
        Header(response, "Cache-Control").Should().Contain("no-store");
    }

    [Fact]
    public async Task InvokeAsync_stamps_the_style_nonce_into_the_policy_and_the_context()
    {
        using var client = api.CreateTenantClient();
        using var request = WithSeed(MonitorPath, StyleNonce.NewSeed());

        using var response = await client.SendAsync(request);

        var policy = Header(response, "Content-Security-Policy");
        policy.Should().MatchRegex("style-src 'self' 'nonce-[^']+'");
        policy.Should().NotContain(ContentSecurityPolicy.StyleNoncePlaceholder);
    }

    [Fact]
    public async Task InvokeAsync_gives_the_same_browser_the_same_nonce()
    {
        // ZAP 10104 compares two responses for one page: one browser must get one shell.
        using var client = api.CreateTenantClient();
        var seed = StyleNonce.NewSeed();
        var policies = new List<string>();
        for (var i = 0; i < 2; i++)
        {
            using var request = WithSeed(MonitorPath, seed);
            using var response = await client.SendAsync(request);
            policies.Add(Header(response, "Content-Security-Policy"));
        }

        policies[0].Should().NotBeEmpty();
        policies[0].Should().Be(policies[1]);
    }

    [Fact]
    public async Task Apply_sets_immutable_cache_for_assets()
    {
        using var client = api.CreateTenantClient();

        using var response = await client.GetAsync("/assets/index.js");

        Header(response, "Cache-Control").Should().Contain("immutable");
    }
}
