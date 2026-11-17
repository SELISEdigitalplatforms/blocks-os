using System.Net;
using Blocks.Hosting.Routing;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Shared.Tests.Hosting;

/// <summary>
/// The gateway retarget sends <c>api.domain.com/&lt;area&gt;/v4/&lt;rest&gt;</c> to <c>/api/&lt;area&gt;/&lt;rest&gt;</c>.
/// When the gateway reached the old service through its host's ingress, that ingress sent some <c>/api/&lt;rest&gt;</c>
/// paths to another service (os host <c>/api/Key/*</c> to localization, data host <c>/api/Log/*</c> to os). The Api
/// does the same for an area path the area does not serve: the os host by the legacy os-host rule, the other hosts by
/// their old ingress rules (<see cref="OldHostIngressRules"/>). A path the area serves, for any method, is never
/// changed. Each endpoint answers with the path it was reached at; a 404 echoes the path the rewrite left.
/// </summary>
public sealed class GatewayCrossServiceRewriteTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddLegacyOsRouteRewrite();
        builder.Services.AddOldHostIngressRules(
        [
            new OldHostIngressRule("data", "/api"), // the host's own service: not a cross-service rule
            new OldHostIngressRule("data", "/api/Log"),
            new OldHostIngressRule("data", "/api/Notification/Save"),
            new OldHostIngressRule("data", "/NotificationHub"), // outside /api: not for the Api
            new OldHostIngressRule("monitor", "/api/Shared/"),
        ]);
        _app = builder.Build();

        _app.UseLegacyOsRouteRewrite();
        _app.Use((context, next) => HttpMethods.IsOptions(context.Request.Method) ? Echo(context) : next(context));
        _app.UseRouting();
        _app.Use((context, next) => context.GetEndpoint() is null ? NotFound(context) : next(context));

        Map(HttpMethods.Get, "api/os/Log/GetLogs");
        Map(HttpMethods.Post, "api/os/Notification/Save");
        Map(HttpMethods.Get, "api/os/Notification/Gets");
        Map(HttpMethods.Get, "api/os/Project/Get");
        Map(HttpMethods.Get, "api/data/gateway");
        Map(HttpMethods.Get, "api/data/Log/Own"); // data serves something under its own /api/Log rule
        Map(HttpMethods.Get, "api/localization/Key/Gets");
        Map(HttpMethods.Get, "api/localization/Log/GetLogs"); // localization serves it: os and localization
        Map(HttpMethods.Get, "api/monitor/Shared/Thing");
        Map(HttpMethods.Get, "api/monitor/Monitor/GetMonitorList");

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    [Theory]
    // os host: /api/<rest> went to the service that serves it (the legacy os-host rule)
    [InlineData("GET", "/api/os/Key/Gets", "/api/localization/Key/Gets")]
    [InlineData("GET", "/api/OS/Key/Gets", "/api/localization/Key/Gets")]
    [InlineData("GET", "/api/os/key/gets", "/api/localization/key/gets")]
    // data host: its ingress sent /api/Log and /api/Notification/Save to os
    [InlineData("GET", "/api/data/Log/GetLogs", "/api/os/Log/GetLogs")]
    [InlineData("POST", "/api/data/Notification/Save", "/api/os/Notification/Save")]
    [InlineData("GET", "/api/Data/Log/GetLogs", "/api/os/Log/GetLogs")]
    // os host: an old path that names an area (monitor's old MonitorController) resolves as on the os host
    [InlineData("GET", "/api/os/Monitor/GetMonitorList", "/api/monitor/Monitor/GetMonitorList")]
    public async Task A_gateway_path_the_old_host_ingress_sent_to_another_service_goes_to_that_area(string method, string path, string expected)
    {
        using var response = await SendAsync(method, path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be(expected);
    }

    [Theory]
    [InlineData("GET", "/api/os/Project/Get")] // os serves it
    [InlineData("GET", "/api/data/gateway")]
    [InlineData("GET", "/api/data/Log/Own")] // under data's /api/Log rule, but data serves it: area routes win
    [InlineData("GET", "/api/localization/Log/GetLogs")] // localization serves it
    [InlineData("GET", "/api/monitor/Shared/Thing")]
    [InlineData("GET", "/api/monitor/Monitor/GetMonitorList")]
    public async Task A_path_the_area_serves_is_never_changed(string method, string path)
    {
        using var response = await SendAsync(method, path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be(path);
    }

    [Theory]
    [InlineData("GET", "/api/data/Notification/Gets")] // not under a data rule (only /api/Notification/Save is)
    [InlineData("GET", "/api/data/log/GetLogs")] // nginx prefixes are case-sensitive
    [InlineData("GET", "/api/data/Logs/GetLogs")] // whole segments only
    [InlineData("GET", "/api/data/Log/NoSuch")] // under the rule, but no area serves it
    [InlineData("GET", "/api/localization/Project/Get")] // the localization host had no rule for it
    [InlineData("GET", "/api/os/NoSuch/Thing")] // os host: no area serves it
    [InlineData("GET", "/api/os/data/gateway")] // the rest is an area path the area serves: not an old os-host path
    [InlineData("GET", "/api/data/Monitor/GetMonitorList")] // the rest names an area, on a host other than os
    [InlineData("DELETE", "/api/os/Key/Gets")] // no area serves the method
    public async Task Other_area_paths_stay_put(string method, string path)
    {
        using var response = await SendAsync(method, path);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().Be(path);
    }

    [Fact]
    public async Task A_path_the_area_serves_for_another_method_stays_and_answers_405()
    {
        // data serves /api/data/Log/Own for GET only; under data's /api/Log rule, a POST still stays with data.
        using var response = await SendAsync("POST", "/api/data/Log/Own");

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task Query_string_is_kept()
    {
        using var response = await SendAsync("GET", "/api/data/Log/GetLogs?page=2&size=10");

        (await response.Content.ReadAsStringAsync()).Should().Be("/api/os/Log/GetLogs?page=2&size=10");
    }

    [Fact]
    public async Task A_cors_preflight_goes_where_the_request_it_announces_goes()
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/data/Notification/Save");
        request.Headers.Add("Origin", "https://tenant.test");
        request.Headers.Add("Access-Control-Request-Method", "POST");

        using var response = await _client.SendAsync(request);

        (await response.Content.ReadAsStringAsync()).Should().Be("/api/os/Notification/Save");
    }

    [Fact]
    public void Rules_outside_api_and_the_host_own_api_rule_are_dropped()
    {
        var rules = _app.Services.GetRequiredService<OldHostIngressRules>();

        rules.Rules.Should().BeEquivalentTo(
        [
            new OldHostIngressRule("data", "/api/Log"),
            new OldHostIngressRule("data", "/api/Notification/Save"),
            new OldHostIngressRule("monitor", "/api/Shared"),
        ]);
    }

    private void Map(string method, string template) => _app.MapMethods(template, [method], EchoPath);

    private static string EchoPath(HttpContext context) => context.Request.Path + context.Request.QueryString;

    private static Task Echo(HttpContext context) => context.Response.WriteAsync(EchoPath(context));

    private static Task NotFound(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Echo(context);
    }

    private async Task<HttpResponseMessage> SendAsync(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        return await _client.SendAsync(request);
    }
}
