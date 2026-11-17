using System.Net;
using Blocks.Hosting.Routing;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace Shared.Tests.Hosting;

/// <summary>
/// A legacy os-host path (<c>/api/&lt;path&gt;</c>) goes to the area that serves it: os when os has a matching endpoint
/// for the method, else the single other area that has one, else os (so unknown paths 404 as before). Matching uses
/// the registered endpoints (templates, constraints, catch-alls, case-insensitive literals, HTTP method).
/// <para>
/// The host has minimal-API endpoints in several areas; each answers with the path it was reached at. A request no
/// endpoint takes gets 404 with the path the rewrite left, so the tests can see where an unknown path went.
/// </para>
/// </summary>
public sealed class LegacyAreaRouteRewriteTests : IAsyncLifetime
{
    private readonly MutableEndpointDataSource _late = new();
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddLegacyOsRouteRewrite();
        _app = builder.Build();

        _app.UseLegacyOsRouteRewrite();
        // A CORS preflight reaches no endpoint here: answer it with the path the rewrite chose.
        _app.Use((context, next) => HttpMethods.IsOptions(context.Request.Method) ? Echo(context) : next(context));
        _app.UseRouting();
        _app.Use((context, next) => context.GetEndpoint() is null ? NotFound(context) : next(context));

        // os
        Map(HttpMethods.Get, "api/os/Project/Get");
        Map(HttpMethods.Get, "api/os/DataGateway/Get");
        Map(HttpMethods.Post, "api/os/Shared/Save");
        Map(HttpMethods.Post, "api/os/Module/Gets");
        // localization
        Map(HttpMethods.Post, "api/localization/Shared/Save");
        Map(HttpMethods.Get, "api/localization/Key/Gets");
        Map(HttpMethods.Get, "api/localization/Module/Gets");
        Map(HttpMethods.Get, "api/localization/Files/{**path}");
        Map(HttpMethods.Get, "api/localization/Key/Get/{id:int}");
        // data and monitor both serve Twin/Get: ambiguous for a legacy path
        Map(HttpMethods.Get, "api/data/Twin/Get");
        Map(HttpMethods.Get, "api/monitor/Twin/Get");
        Map(HttpMethods.Get, "api/data/gateway");
        // a parameter right after the area, and an endpoint for every method
        Map(HttpMethods.Get, "api/monitor/{tenant}/Reports");
        // an old controller named like its area (monitor's MonitorController): /api/Monitor/GetMonitorList
        Map(HttpMethods.Get, "api/monitor/Monitor/GetMonitorList");
        // logic's copies of other areas' routes (its MonitorController, HealthController and LanguageController)
        Map(HttpMethods.Get, "api/logic/Monitor/GetMonitorList");
        Map(HttpMethods.Get, "api/logic/Monitor/LogicOnly");
        Map(HttpMethods.Get, "api/monitor/Health/Ping/{id}");
        Map(HttpMethods.Get, "api/logic/Health/Ping/{id}");
        Map(HttpMethods.Get, "api/localization/Language/Gets");
        Map(HttpMethods.Get, "api/logic/Language/Gets");
        // three non-os areas: logic yields, but two remain
        Map(HttpMethods.Get, "api/data/Triple/Get");
        Map(HttpMethods.Get, "api/monitor/Triple/Get");
        Map(HttpMethods.Get, "api/logic/Triple/Get");
        Map(HttpMethods.Get, "api/logic/fn/{name}/{version?}");
        _app.Map("api/logic/Any/Thing", EchoPath);

        ((IEndpointRouteBuilder)_app).DataSources.Add(_late);

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    [Theory]
    [InlineData("GET", "/api/Project/Get", "/api/os/Project/Get")] // os-owned
    [InlineData("GET", "/api/DataGateway/Get", "/api/os/DataGateway/Get")]
    [InlineData("GET", "/api/Key/Gets", "/api/localization/Key/Gets")] // localization only
    [InlineData("GET", "/api/key/GETS", "/api/localization/key/GETS")] // literals match case-insensitively
    [InlineData("POST", "/api/Shared/Save", "/api/os/Shared/Save")] // os and localization: os
    [InlineData("GET", "/api/Module/Gets", "/api/localization/Module/Gets")] // GET only in localization
    [InlineData("POST", "/api/Module/Gets", "/api/os/Module/Gets")] // POST only in os
    [InlineData("GET", "/api/Files/a/b/c.txt", "/api/localization/Files/a/b/c.txt")] // catch-all
    [InlineData("GET", "/api/Files", "/api/localization/Files")] // empty catch-all
    [InlineData("GET", "/api/Key/Get/42", "/api/localization/Key/Get/42")] // constrained parameter
    [InlineData("GET", "/api/fn/hello", "/api/logic/fn/hello")] // optional parameter absent
    [InlineData("GET", "/api/fn/hello/2", "/api/logic/fn/hello/2")] // optional parameter present
    [InlineData("GET", "/api/t1/Reports", "/api/monitor/t1/Reports")] // parameter first
    [InlineData("PUT", "/api/Any/Thing", "/api/logic/Any/Thing")] // endpoint without a method
    [InlineData("GET", "/api/Monitor/GetMonitorList", "/api/monitor/Monitor/GetMonitorList")] // controller named like its area
    [InlineData("GET", "/api/monitor/GetMonitorList", "/api/monitor/monitor/GetMonitorList")] // the same, any casing
    // logic serves it too: the area the path names wins
    [InlineData("GET", "/api/MONITOR/GetMonitorList", "/api/monitor/MONITOR/GetMonitorList")]
    // only logic serves it under the area-named old controller
    [InlineData("GET", "/api/Monitor/LogicOnly", "/api/logic/Monitor/LogicOnly")]
    // logic and one other non-os area: logic yields to the other
    [InlineData("GET", "/api/Health/Ping/7", "/api/monitor/Health/Ping/7")]
    [InlineData("GET", "/api/Language/Gets", "/api/localization/Language/Gets")]
    public async Task A_legacy_path_goes_to_the_area_that_serves_it(string method, string path, string expected)
    {
        using var response = await SendAsync(method, path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be(expected);
    }

    [Theory]
    [InlineData("GET", "/api/NoSuch/Thing", "/api/os/NoSuch/Thing")] // unknown
    [InlineData("GET", "/api/Twin/Get", "/api/os/Twin/Get")] // two non-os areas: ambiguous
    [InlineData("GET", "/api/Triple/Get", "/api/os/Triple/Get")] // logic yields, two remain: ambiguous
    [InlineData("GET", "/api/Key/Get/abc", "/api/os/Key/Get/abc")] // constraint fails
    [InlineData("DELETE", "/api/Key/Gets", "/api/os/Key/Gets")] // no area serves the method
    [InlineData("GET", "/api/fn/a/b/c", "/api/os/fn/a/b/c")] // too many segments
    [InlineData("HEAD", "/api/Key/Gets", "/api/os/Key/Gets")] // routing does not treat HEAD as GET
    public async Task A_legacy_path_no_single_area_serves_goes_to_os_and_404s(string method, string path, string expected)
    {
        using var response = await SendAsync(method, path);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        if (method != "HEAD")
        {
            (await response.Content.ReadAsStringAsync()).Should().Be(expected);
        }
    }

    [Theory]
    [InlineData("/api/data/gateway")]
    [InlineData("/api/localization/Key/Gets")]
    [InlineData("/api/Localization/Key/Gets")]
    [InlineData("/api/os/Project/Get")]
    [InlineData("/api/OS/Project/Get")]
    [InlineData("/api/monitor/Monitor/GetMonitorList")]
    [InlineData("/api/monitor/t1/Reports")]
    public async Task An_area_path_is_not_rewritten(string path)
    {
        using var response = await SendAsync("GET", path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be(path);
    }

    [Theory]
    // (/api/os/Key/Gets goes to localization: the gateway's os host path, see GatewayCrossServiceRewriteTests)
    [InlineData("/api/data/Key/Gets")] // no old data-host ingress rule for /api/Key here
    [InlineData("/api/Monitor/NoSuchAction")]
    [InlineData("/api/monitor/Reports")] // api/monitor/{tenant}/Reports must not claim it (tenant = "monitor")
    public async Task An_area_path_the_area_does_not_serve_stays_put_and_404s(string path)
    {
        using var response = await SendAsync("GET", path);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().Be(path);
    }

    [Fact]
    public async Task Query_string_is_kept()
    {
        using var response = await SendAsync("GET", "/api/Key/Gets?moduleId=7&x=a%20b");

        (await response.Content.ReadAsStringAsync()).Should().Be("/api/localization/Key/Gets?moduleId=7&x=a%20b");
    }

    [Theory]
    [InlineData("GET", "/api/Module/Gets", "/api/localization/Module/Gets")]
    [InlineData("POST", "/api/Module/Gets", "/api/os/Module/Gets")]
    public async Task A_cors_preflight_goes_where_the_request_it_announces_goes(string requested, string path, string expected)
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, path);
        request.Headers.Add("Origin", "https://studio.test");
        request.Headers.Add("Access-Control-Request-Method", requested);

        using var response = await _client.SendAsync(request);

        (await response.Content.ReadAsStringAsync()).Should().Be(expected);
    }

    [Fact]
    public async Task An_endpoint_added_after_start_is_seen_once_its_data_source_signals_a_change()
    {
        using (var before = await SendAsync("GET", "/api/Late/Added"))
        {
            (await before.Content.ReadAsStringAsync()).Should().Be("/api/os/Late/Added");
        }

        _late.Add(HttpMethods.Get, "api/localization/Late/Added");

        using var after = await SendAsync("GET", "/api/Late/Added");
        after.StatusCode.Should().Be(HttpStatusCode.OK);
        (await after.Content.ReadAsStringAsync()).Should().Be("/api/localization/Late/Added");
    }

    [Theory]
    [InlineData("POST", "/api/Shared/Save", new[] { Areas.Os, Areas.Localization })]
    [InlineData("GET", "/api/Twin/Get", new[] { Areas.Data, Areas.Monitor })]
    [InlineData("GET", "/api/Key/Gets", new[] { Areas.Localization })]
    [InlineData("GET", "/api/NoSuch/Thing", new string[0])]
    [InlineData("GET", "/api/data/gateway", new string[0])] // not a legacy path
    [InlineData("GET", "/api/Monitor/GetMonitorList", new[] { Areas.Logic, Areas.Monitor })] // area-named old controller, logic's copy too
    [InlineData("GET", "/api/Health/Ping/7", new[] { Areas.Logic, Areas.Monitor })]
    public void Areas_serving_lists_every_area_with_a_matching_endpoint(string method, string path, string[] expected)
    {
        var resolver = _app.Services.GetRequiredService<LegacyOsRouteResolver>();

        resolver.AreasServing(method, path).Should().Equal(expected);
    }

    [Fact]
    public async Task Use_without_the_service_registration_fails_naming_it()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();

        var use = () => app.UseLegacyOsRouteRewrite();

        use.Should().Throw<InvalidOperationException>().WithMessage("*AddLegacyOsRouteRewrite*");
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

    /// <summary>An endpoint data source that can gain endpoints after the host started, signalling the change.</summary>
    private sealed class MutableEndpointDataSource : EndpointDataSource
    {
        private readonly Lock _gate = new();
        private readonly List<Endpoint> _endpoints = [];
        private CancellationTokenSource _changed = new();

        public override IReadOnlyList<Endpoint> Endpoints
        {
            get
            {
                lock (_gate)
                {
                    return _endpoints.ToArray();
                }
            }
        }

        public override IChangeToken GetChangeToken()
        {
            lock (_gate)
            {
                return new CancellationChangeToken(_changed.Token);
            }
        }

        public void Add(string method, string template)
        {
            var builder = new RouteEndpointBuilder(Echo, RoutePatternFactory.Parse(template), order: 0);
            builder.Metadata.Add(new HttpMethodMetadata([method]));
            CancellationTokenSource previous;
            lock (_gate)
            {
                _endpoints.Add(builder.Build());
                previous = _changed;
                _changed = new CancellationTokenSource();
            }

            previous.Cancel();
            previous.Dispose();
        }
    }
}
