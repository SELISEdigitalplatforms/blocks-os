using System.Net;
using Blocks.Hosting.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Shared.Tests.Hosting;

public class ForwardedHeadersSetupTests
{
    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [Fact]
    public void Known_proxies_and_networks_are_trusted()
    {
        var services = new ServiceCollection();
        services.AddBlocksForwardedHeaders(Config(new()
        {
            ["ForwardedHeaders:KnownProxies:0"] = "10.0.0.1",
            ["ForwardedHeaders:KnownProxies:1"] = "not-an-ip",
            ["ForwardedHeaders:KnownNetworks:0"] = "10.1.0.0/16",
        }));

        var options = services.BuildServiceProvider().GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;

        options.ForwardedHeaders.Should().Be(ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);
        options.KnownProxies.Should().Equal(IPAddress.Parse("10.0.0.1"));
        options.KnownIPNetworks.Should().ContainSingle().Which.ToString().Should().Be("10.1.0.0/16");
    }

    [Fact]
    public void Without_configuration_nothing_is_registered()
    {
        var services = new ServiceCollection().AddOptions();
        services.AddBlocksForwardedHeaders(Config(new()));

        var options = services.BuildServiceProvider().GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;

        options.ForwardedHeaders.Should().Be(ForwardedHeaders.None);
    }

    [Theory]
    [InlineData("/app/x", "203.0.113.9")]
    [InlineData("/api/os/Project/Get", "203.0.113.9")]
    [InlineData("/api/data/x", "10.0.0.1")]
    [InlineData("/api/logic/proxy/gateway/x", "10.0.0.1")]
    public async Task Forwarded_headers_apply_to_os_and_the_console_only(string path, string expectedIp)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddBlocksForwardedHeaders(Config(new() { ["ForwardedHeaders:KnownProxies:0"] = "10.0.0.1" }));
        await using var app = builder.Build();
        app.Use((context, next) =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
            return next(context);
        });
        app.UseBlocksForwardedHeaders();
        app.Run(context => context.Response.WriteAsync(context.Connection.RemoteIpAddress!.ToString()));
        await app.StartAsync();

        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Forwarded-For", "203.0.113.9");
        using var response = await app.GetTestClient().SendAsync(request);

        (await response.Content.ReadAsStringAsync()).Should().Be(expectedIp);
    }
}
