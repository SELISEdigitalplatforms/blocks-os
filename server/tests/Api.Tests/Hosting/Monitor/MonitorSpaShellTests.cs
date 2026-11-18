// Moved from import/blocks-monitor/server/XUnitTest/Api/Middleware/SpaShellTests.cs (cut-off a01fd4f6). monitor's own copy of
// this code is now the one in Blocks.Hosting (design 7.5: one console); see docs/test-exclusions.md.
using System.Net;
using System.Text.RegularExpressions;
using Blocks.Hosting.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Http;

namespace Api.Tests.Hosting.Monitor;

/// <summary>
/// monitor's SpaShell tests. <c>IsRootRequest</c> and <c>ReadTemplateAsync</c> are the same functions in Blocks.Hosting.
/// <c>WriteAsync</c>/<c>InvokeAsync</c> became <c>MapSpaFallback</c>; their four tests run against the merged Api's
/// console (<see cref="MonitorSpaShellPipelineTests"/>), with the same expectations.
/// </summary>
public class MonitorSpaShellTests
{
    private const string Template = "<head><meta name=\"csp-nonce\" nonce=\"" + ContentSecurityPolicy.StyleNoncePlaceholder + "\" /></head>";

    private static DefaultHttpContext Context(string method, string path, string nonce = "n0nce")
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Items[ConsoleSecurity.StyleNonceItemKey] = nonce;
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static string Body(HttpContext context)
    {
        context.Response.Body.Position = 0;
        return new StreamReader(context.Response.Body).ReadToEnd();
    }

    [Theory]
    [InlineData("GET", "/", true)]
    [InlineData("HEAD", "/", true)]
    [InlineData("GET", "", true)]
    [InlineData("GET", "/index.html", true)]
    [InlineData("GET", "/INDEX.HTML", true)]
    [InlineData("POST", "/", false)]
    [InlineData("GET", "/app/console", false)]
    [InlineData("GET", "/assets/index.js", false)]
    public void IsRootRequest_matches_only_reads_of_the_root_shell(string method, string path, bool expected)
    {
        SpaShell.IsRootRequest(Context(method, path).Request).Should().Be(expected);
    }

    [Fact]
    public async Task ReadTemplateAsync_reads_index_html_from_the_web_root()
    {
        var root = Directory.CreateTempSubdirectory("spa-shell-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "index.html"), Template);

            (await SpaShell.ReadTemplateAsync(root.FullName)).Should().Be(Template);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ReadTemplateAsync_returns_null_without_a_built_client()
    {
        var root = Directory.CreateTempSubdirectory("spa-shell-");
        try
        {
            (await SpaShell.ReadTemplateAsync(root.FullName)).Should().BeNull();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}

/// <summary>
/// The four tests of monitor's <c>SpaShell.WriteAsync</c>/<c>InvokeAsync</c>, run through the merged Api's console
/// (Blocks.Hosting <c>MapSpaFallback</c>, the stub shell of <see cref="ApiFactory"/>): same behaviour, one console.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class MonitorSpaShellPipelineTests(ApiFactory api)
{
    private static string NonceOf(HttpResponseMessage response)
    {
        var policy = response.Headers.NonValidated.TryGetValues("Content-Security-Policy", out var csp) ? csp.ToString() : string.Empty;
        return Regex.Match(policy, "'nonce-([^']+)'").Groups[1].Value;
    }

    [Fact]
    public async Task WriteAsync_renders_the_shell_with_the_response_nonce()
    {
        using var client = api.CreateTenantClient();

        using var response = await client.GetAsync("/app/console");

        response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        var nonce = NonceOf(response);
        nonce.Should().NotBeNullOrEmpty();
        (await response.Content.ReadAsStringAsync()).Should().Contain("content=\"" + nonce + "\"");
    }

    [Fact]
    public async Task WriteAsync_answers_404_to_other_methods()
    {
        using var client = api.CreateTenantClient();

        using var response = await client.PostAsync("/app/console", null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().NotBe("text/html");
    }

    [Fact]
    public async Task InvokeAsync_serves_the_root_without_calling_the_next_middleware()
    {
        using var client = api.CreateTenantClient();

        using var response = await client.GetAsync("/");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("content=\"" + NonceOf(response) + "\"");
    }

    [Fact]
    public async Task InvokeAsync_passes_other_requests_on()
    {
        using var client = api.CreateTenantClient();

        using var response = await client.GetAsync("/assets/index.js");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, "a missing asset is not answered with the shell");
    }
}
