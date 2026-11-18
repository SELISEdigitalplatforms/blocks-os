using Blocks.Hosting.Routing;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Shared.Tests.Hosting;

public sealed class LegacyOsRouteRewriteTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddLegacyOsRouteRewrite();
        _app = builder.Build();
        _app.UseLegacyOsRouteRewrite();
        _app.Run(context => context.Response.WriteAsync(context.Request.Path + context.Request.QueryString));
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    [Theory]
    [InlineData("/api/Project/Get", "/api/os/Project/Get")]
    [InlineData("/api/DataGateway/Get", "/api/os/DataGateway/Get")]
    [InlineData("/api/Log/Gets", "/api/os/Log/Gets")]
    [InlineData("/api/data/gateway", "/api/data/gateway")]
    [InlineData("/api/OS/Project/Get", "/api/OS/Project/Get")]
    [InlineData("/api/Logic/fn/1", "/api/Logic/fn/1")]
    [InlineData("/api/localization/Key/Save", "/api/localization/Key/Save")]
    [InlineData("/api/monitor/Monitor/reports", "/api/monitor/Monitor/reports")]
    [InlineData("/ping", "/ping")]
    [InlineData("/app/x", "/app/x")]
    [InlineData("/apidocs/x", "/apidocs/x")]
    [InlineData("/api", "/api")]
    public async Task Rewrites_only_api_paths_whose_first_segment_is_not_an_area(string path, string expected)
    {
        var seen = await _client.GetStringAsync(path);

        seen.Should().Be(expected);
    }

    [Fact]
    public async Task Query_string_is_kept()
    {
        var seen = await _client.GetStringAsync("/api/Project/Get?itemId=7&x=a%20b");

        seen.Should().Be("/api/os/Project/Get?itemId=7&x=a%20b");
    }
}
