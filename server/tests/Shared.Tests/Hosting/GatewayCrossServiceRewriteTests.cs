using System.Net;
using Blocks.Hosting.Routing;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;

namespace Shared.Tests.Hosting;

/// <summary>
/// The gateway retarget sends <c>api.domain.com/&lt;area&gt;/v4/&lt;rest&gt;</c> to <c>/api/&lt;area&gt;/&lt;rest&gt;</c>.
/// Behind the old hosts' ingresses some <c>/api/&lt;rest&gt;</c> reached another service (os host <c>/api/Key/*</c> to
/// localization; the old data console's own-host calls <c>/api/Log/*</c>, <c>/api/Notification/*</c> to os). The Api
/// applies the old hosts' default rule, the one the alias tool uses for a path with no named backend: an area path the
/// area serves for no method goes to os when os serves it, else to the single other area that does (logic yields, as for
/// a legacy os-host path); otherwise it stays (404). Area routes always win. Each endpoint answers with the path it was
/// reached at; a 404 echoes the path the rewrite left.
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
        _app = builder.Build();

        _app.UseLegacyOsRouteRewrite();
        _app.Use((context, next) => HttpMethods.IsOptions(context.Request.Method) ? Echo(context) : next(context));
        _app.UseRouting();
        _app.Use((context, next) => context.GetEndpoint() is null ? NotFound(context) : next(context));

        Map(HttpMethods.Get, "api/os/Log/GetLogs");
        Map(HttpMethods.Post, "api/os/Notification/Save");
        Map(HttpMethods.Delete, "api/os/Notification/Delete");
        Map(HttpMethods.Get, "api/os/Project/Get");
        Map(HttpMethods.Post, "api/os/captcha/save");
        Map(HttpMethods.Get, "api/data/gateway");
        Map(HttpMethods.Get, "api/data/Log/Own"); // data serves something under /Log itself
        Map(HttpMethods.Get, "api/localization/Key/Gets");
        Map(HttpMethods.Get, "api/localization/Log/GetLogs"); // os and localization: os wins
        Map(HttpMethods.Get, "api/monitor/Health/Ping/{id}");
        Map(HttpMethods.Get, "api/logic/Health/Ping/{id}"); // logic and monitor: logic yields
        Map(HttpMethods.Get, "api/data/Twin/Get");
        Map(HttpMethods.Get, "api/monitor/Twin/Get"); // two non-os areas: ambiguous
        Map(HttpMethods.Get, "api/monitor/Monitor/GetMonitorList");

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    [Theory]
    // os host: Key/* went to localization
    [InlineData("GET", "/api/os/Key/Gets", "/api/localization/Key/Gets")]
    [InlineData("GET", "/api/OS/Key/Gets", "/api/localization/Key/Gets")]
    // data host: the old data console's os paths
    [InlineData("GET", "/api/data/Log/GetLogs", "/api/os/Log/GetLogs")]
    [InlineData("POST", "/api/data/Notification/Save", "/api/os/Notification/Save")]
    [InlineData("DELETE", "/api/data/Notification/Delete", "/api/os/Notification/Delete")]
    [InlineData("POST", "/api/data/captcha/save", "/api/os/captcha/save")]
    [InlineData("GET", "/api/Data/Log/GetLogs", "/api/os/Log/GetLogs")]
    // any host: os first, then the one other area
    [InlineData("GET", "/api/localization/Project/Get", "/api/os/Project/Get")]
    [InlineData("GET", "/api/monitor/Log/GetLogs", "/api/os/Log/GetLogs")] // os and localization serve it: os
    [InlineData("GET", "/api/data/Key/Gets", "/api/localization/Key/Gets")]
    [InlineData("GET", "/api/data/Health/Ping/7", "/api/monitor/Health/Ping/7")] // logic yields to monitor
    // an old path that names an area (monitor's old MonitorController)
    [InlineData("GET", "/api/os/Monitor/GetMonitorList", "/api/monitor/Monitor/GetMonitorList")]
    [InlineData("GET", "/api/data/Monitor/GetMonitorList", "/api/monitor/Monitor/GetMonitorList")]
    public async Task A_gateway_path_the_area_does_not_serve_goes_to_the_area_that_does(string method, string path, string expected)
    {
        using var response = await SendAsync(method, path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be(expected);
    }

    [Theory]
    [InlineData("GET", "/api/os/Project/Get")]
    [InlineData("GET", "/api/data/gateway")]
    [InlineData("GET", "/api/data/Log/Own")]
    [InlineData("GET", "/api/localization/Log/GetLogs")] // localization serves it, though os does too
    [InlineData("GET", "/api/logic/Health/Ping/7")] // logic serves it, though monitor does too
    [InlineData("GET", "/api/monitor/Monitor/GetMonitorList")]
    public async Task A_path_the_area_serves_is_never_changed(string method, string path)
    {
        using var response = await SendAsync(method, path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be(path);
    }

    [Theory]
    [InlineData("GET", "/api/data/Log/NoSuch")] // no area serves it
    [InlineData("GET", "/api/os/NoSuch/Thing")]
    [InlineData("GET", "/api/os/Twin/Get")] // data and monitor serve it: ambiguous
    [InlineData("GET", "/api/os/data/gateway")] // the rest is an area path the area serves: not an old path
    [InlineData("DELETE", "/api/os/Key/Gets")] // no area serves the method
    [InlineData("GET", "/api/data//Log/GetLogs")] // empty segment
    public async Task Other_area_paths_stay_put(string method, string path)
    {
        using var response = await SendAsync(method, path);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().Be(path);
    }

    [Fact]
    public async Task A_path_the_area_serves_for_another_method_stays_and_answers_405()
    {
        // data serves /api/data/Log/Own for GET only; os does not serve it either way, but data's route wins.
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
