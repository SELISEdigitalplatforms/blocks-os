using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Routing;

/// <summary>
/// The console and the API share the host (design §7.4): routes outside <c>/api</c> get the console shell with the
/// runtime placeholders rewritten (the stub <c>index.html</c> in <see cref="ApiFactory.WebRoot"/>); nothing under
/// <c>/api</c> ever does.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ConsoleShellTests(ApiFactory api)
{
    [Theory]
    [InlineData("/")]
    [InlineData("/projects/123/settings")]
    public async Task A_console_route_gets_the_shell_with_runtime_values(string path)
    {
        using var client = api.CreateTenantClient();

        using var response = await client.GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("text/html");
        body.Should().Contain("data-client=\"os-client\"").And.Contain("data-api=\"https://os.test\"");
        body.Should().NotContain("__BLOCKS_").And.NotContain("__CSP_STYLE_NONCE__");
    }

    [Theory]
    [InlineData("/api/os/NoSuchController/NoSuchAction")]
    [InlineData("/api/NoSuchController/NoSuchAction")]
    public async Task An_unknown_api_path_is_404_and_not_the_console(string path)
    {
        using var client = api.CreateTenantClient();

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().NotBe("text/html");
    }

    [Theory]
    [InlineData("/api/os/Version")]
    [InlineData("/api/Version")]
    public async Task A_wrong_verb_on_an_os_route_is_405(string path)
    {
        using var client = api.CreateTenantClient();

        using var response = await client.PostAsync(path, content: null);

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.ContentType?.MediaType.Should().NotBe("text/html");
    }

    [Fact]
    public void The_test_host_web_root_is_the_temp_stub_folder_not_the_source_tree()
    {
        var env = api.Services.GetRequiredService<IWebHostEnvironment>();

        Path.GetFullPath(env.WebRootPath).Should().Be(Path.GetFullPath(api.WebRoot));
        Path.GetFullPath(env.WebRootPath).Should().NotStartWith(Path.GetFullPath(RepoPaths.ApiProject));
    }
}
