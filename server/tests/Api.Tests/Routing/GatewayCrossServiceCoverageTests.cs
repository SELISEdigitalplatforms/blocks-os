using System.Text.Json;
using System.Text.RegularExpressions;
using Api.Tests.Parity;
using Blocks.Hosting.Routing;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Routing;

/// <summary>
/// The gateway retarget sends <c>&lt;area&gt;/v4/&lt;rest&gt;</c> to <c>/api/&lt;area&gt;/&lt;rest&gt;</c>. Behind the old
/// hosts' ingresses some <c>/api/&lt;rest&gt;</c> reached another service. The Api applies the old hosts' default rule
/// (the alias tool's rule for a path with no named backend) to an area path the area does not serve: os first, then the
/// one other area, with the legacy os-host tie-breaks. These tests run the real Api's resolver over the real cut-off
/// snapshots: every route of another area reached through any host's gateway path goes to its owner, and no route an
/// area serves is ever changed.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class GatewayCrossServiceCoverageTests(ApiFactory api)
{
    private static readonly string[] AllAreas = [Areas.Os, Areas.Data, Areas.Logic, Areas.Localization, Areas.Monitor];

    /// <summary>
    /// os paths the old data console called on its own host (blocks-data client at the cut-off,
    /// <c>endpoint.constant.ts</c>; <c>docs/devops-handoff.md</c>, data): through the data gateway path they reach os.
    /// </summary>
    [Theory]
    [InlineData("POST", "/api/data/Log/GetLogs")]
    [InlineData("GET", "/api/data/Log/Live")]
    [InlineData("POST", "/api/data/Notification/Save")]
    [InlineData("DELETE", "/api/data/Notification/Delete")]
    [InlineData("GET", "/api/data/Storage/Gets")]
    [InlineData("POST", "/api/data/captcha/save")]
    [InlineData("GET", "/api/data/captcha/list")]
    [InlineData("POST", "/api/data/ApiEndpointConfig/GetList")]
    [InlineData("POST", "/api/data/ApiEndpointConfig/Update")]
    [InlineData("POST", "/api/data/ApiEndpointConfig/BulkUpdate")]
    public void The_old_data_consoles_os_paths_reach_os_through_the_data_gateway_path(string method, string path)
    {
        var resolver = api.Services.GetRequiredService<LegacyOsRouteResolver>();

        resolver.AreaServes(Areas.Os, method, path["/api/data".Length..]).Should().BeTrue("it is an os route of the snapshot");
        resolver.ResolveArea(method, path).Should().Be(Areas.Os);
    }

    [Theory]
    [InlineData("POST", "/api/os/Key/Gets")]
    [InlineData("GET", "/api/os/Key/GetUilmFile")]
    [InlineData("GET", "/api/os/Language/Gets")]
    public void The_os_hosts_localization_paths_reach_localization_through_the_os_gateway_path(string method, string path)
    {
        api.Services.GetRequiredService<LegacyOsRouteResolver>().ResolveArea(method, path).Should().Be(Areas.Localization);
    }

    [Fact]
    public void Every_route_of_another_area_reached_through_a_hosts_gateway_path_goes_to_its_owner()
    {
        var resolver = api.Services.GetRequiredService<LegacyOsRouteResolver>();
        var wrong = new List<string>();
        var checkedRoutes = 0;

        foreach (var host in AllAreas)
        {
            foreach (var entry in AllAreas.Where(a => a != host).SelectMany(Snapshot))
            {
                var rest = SamplePath(resolver, entry)["/api".Length..];
                if (HostServes(resolver, host, rest))
                {
                    continue; // the host's own route wins
                }

                var expected = Owner(resolver, entry.Method, rest, host);
                var resolved = resolver.ResolveArea(entry.Method, $"/api/{host}{rest}");
                checkedRoutes += expected is null ? 0 : 1;
                if (resolved != expected)
                {
                    wrong.Add($"{entry.Method} /api/{host}{rest} -> {resolved ?? "(stays)"}, expected {expected ?? "(stays)"}");
                }
            }
        }

        string.Join(Environment.NewLine, wrong).Should().BeEmpty();
        checkedRoutes.Should().BeGreaterThan(1000, "every host reaches the other areas' routes");
    }

    [Fact]
    public void No_route_an_area_serves_is_changed()
    {
        var resolver = api.Services.GetRequiredService<LegacyOsRouteResolver>();
        var changed = new List<string>();
        var checkedRoutes = 0;

        foreach (var entry in AllAreas.SelectMany(Snapshot))
        {
            var rest = SamplePath(resolver, entry)["/api".Length..];
            var path = $"/api/{entry.Area}{rest}";
            checkedRoutes += HostServes(resolver, entry.Area, rest) ? 1 : 0;
            if (resolver.ResolveArea(entry.Method, path) is { } area)
            {
                changed.Add($"{entry.Method} {path} -> {area}");
            }
        }

        string.Join(Environment.NewLine, changed).Should().BeEmpty("area routes win over the gateway fallback");
        checkedRoutes.Should().Be(AllAreas.SelectMany(Snapshot).Count(), "every snapshot route is an endpoint of its area");
    }

    /// <summary>
    /// Who answers <c>/api&lt;rest&gt;</c> under the old hosts' default rule: os first, then the one other area (logic
    /// yields to one other); an area-named path as the legacy os-host rule; <c>null</c> when nobody or several.
    /// </summary>
    private static string? Owner(LegacyOsRouteResolver resolver, string method, string rest, string host)
    {
        var first = rest.Split('/', StringSplitOptions.RemoveEmptyEntries)[0];
        if (Areas.All.Contains(first))
        {
            return resolver.ResolveArea(method, "/api" + rest) is { } named && named != host ? named : null;
        }

        var serving = AllAreas.Where(a => a != host && resolver.AreaServes(a, method, rest)).ToList();
        return serving.Contains(Areas.Os) ? Areas.Os
            : serving.Count == 1 ? serving[0]
            : serving.Count == 2 && serving.Contains(Areas.Logic) ? serving.Single(a => a != Areas.Logic)
            : null;
    }

    /// <summary>Whether the area has an endpoint at <c>/api/&lt;area&gt;&lt;rest&gt;</c> for any method.</summary>
    private static bool HostServes(LegacyOsRouteResolver resolver, string area, string rest) =>
        resolver.AreaServes(area, method: null, rest);

    private static List<EndpointParityTests.SnapshotEntry> Snapshot(string area)
    {
        var json = File.ReadAllText(RepoPaths.Output("Parity", "snapshot", area + ".json"));
        var snapshot = JsonSerializer.Deserialize<List<EndpointParityTests.SnapshotEntry>>(
            json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        return [.. snapshot.Where(e => e.Template.StartsWith("api/", StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>A concrete path for the template: parameters become <c>42</c>, or <c>x42</c> when its area does not take that.</summary>
    private static string SamplePath(LegacyOsRouteResolver resolver, EndpointParityTests.SnapshotEntry entry)
    {
        var numeric = "/" + Regex.Replace(entry.Template, "{[^}]*}", "42");
        return resolver.AreaServes(entry.Area, entry.Method, numeric["/api".Length..])
            ? numeric
            : "/" + Regex.Replace(entry.Template, "{[^}]*}", "x42");
    }
}
