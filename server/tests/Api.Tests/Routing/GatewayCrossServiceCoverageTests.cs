using System.Text.Json;
using System.Text.RegularExpressions;
using Api.Composition;
using Api.Tests.Parity;
using Blocks.Hosting.Routing;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Routing;

/// <summary>
/// The gateway retarget sends <c>&lt;area&gt;/v4/&lt;rest&gt;</c> to <c>/api/&lt;area&gt;/&lt;rest&gt;</c>. When the gateway
/// reached an old service through its host's ingress, that ingress sent some <c>/api/&lt;rest&gt;</c> to another service.
/// These tests run the real Api's resolver over the real cut-off snapshots: every such cross-service route goes to its
/// area, and no route an area serves is ever changed. The old hosts' rules are the old-ingress reference table the
/// alias-table generator reads (<c>tools/alias-table/examples</c>); the os host's rule is the legacy os-host rule.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class GatewayCrossServiceCoverageTests(ApiFactory api)
{
    private static readonly string[] AllAreas = [Areas.Os, Areas.Data, Areas.Logic, Areas.Localization, Areas.Monitor];

    /// <summary>
    /// Old-host rules under which the host itself and another area both have snapshot routes ("area /api/prefix:
    /// host route count, other areas"). The host's own routes win there; a new overlap must be looked at and listed.
    /// </summary>
    public static readonly string[] MixedRules =
    [
    ];

    [Fact]
    public void The_Api_reads_the_old_ingress_table_of_the_alias_table_tool()
    {
        var examples = Path.Combine(RepoPaths.Server, "..", "tools", "alias-table", "examples");
        var fromDisk = Directory.GetFiles(examples, "*.yaml").Order(StringComparer.Ordinal)
            .SelectMany(f => OldHostIngressTable.Parse(File.ReadAllText(f), f))
            .ToList();

        OldHostIngressTable.Load().Should().Equal(fromDisk, "the Api embeds tools/alias-table/examples/*.yaml, not a copy");
        api.Services.GetRequiredService<OldHostIngressRules>().Rules.Should().Contain(
        [
            new OldHostIngressRule(Areas.Data, "/api/Log"),
            new OldHostIngressRule(Areas.Data, "/api/Notification/Save"),
        ]);
    }

    [Fact]
    public void Every_route_an_old_host_ingress_sent_to_another_service_goes_to_that_area_through_the_gateway_path()
    {
        var resolver = api.Services.GetRequiredService<LegacyOsRouteResolver>();
        var rules = api.Services.GetRequiredService<OldHostIngressRules>().Rules;
        var all = AllAreas.SelectMany(Snapshot).ToList();
        var wrong = new List<string>();
        var checkedRoutes = 0;

        foreach (var rule in rules)
        {
            var prefix = Segments(rule.PathPrefix)[1..];
            foreach (var entry in all.Where(e => e.Area != rule.Area && Under(e.Template, prefix)))
            {
                var rest = SamplePath(resolver, entry)["/api".Length..];
                var expected = Owner(resolver, entry.Method, rest, rule.Area);
                if (expected is null || HostServes(resolver, rule.Area, rest))
                {
                    continue; // no single owner, or the host serves it itself (area routes win)
                }

                checkedRoutes++;
                var resolved = resolver.ResolveArea(entry.Method, $"/api/{rule.Area}{rest}");
                if (resolved != expected)
                {
                    wrong.Add($"{entry.Method} /api/{rule.Area}{rest} -> {resolved ?? "(stays)"}, expected {expected}");
                }
            }
        }

        string.Join(Environment.NewLine, wrong).Should().BeEmpty();
        checkedRoutes.Should().BeGreaterThan(0, "data's old ingress sent /api/Log/* to os");
        resolver.ResolveArea("POST", "/api/data/Log/GetLogs").Should().Be(Areas.Os);
    }

    [Fact]
    public void Every_old_os_host_path_to_another_area_goes_there_through_the_os_gateway_path()
    {
        var resolver = api.Services.GetRequiredService<LegacyOsRouteResolver>();
        var wrong = new List<string>();
        var checkedRoutes = 0;

        foreach (var entry in AllAreas.Where(a => a != Areas.Os).SelectMany(Snapshot))
        {
            var rest = SamplePath(resolver, entry)["/api".Length..];
            var legacy = resolver.ResolveArea(entry.Method, "/api" + rest);
            if (legacy is null || legacy == Areas.Os || HostServes(resolver, Areas.Os, rest))
            {
                continue; // an area-named path the area serves, or os's
            }

            checkedRoutes++;
            var resolved = resolver.ResolveArea(entry.Method, "/api/os" + rest);
            if (resolved != legacy)
            {
                wrong.Add($"{entry.Method} /api/os{rest} -> {resolved ?? "(stays)"}, expected {legacy} as /api{rest}");
            }
        }

        string.Join(Environment.NewLine, wrong).Should().BeEmpty();
        checkedRoutes.Should().BeGreaterThan(0, "the os host sent /api/Key/* to localization");
        resolver.ResolveArea("POST", "/api/os/Key/Gets").Should().Be(Areas.Localization);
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

        string.Join(Environment.NewLine, changed).Should().BeEmpty("area routes win over every old-host rule");
        checkedRoutes.Should().Be(AllAreas.SelectMany(Snapshot).Count(), "every snapshot route is an endpoint of its area");
    }

    [Fact]
    public void Old_host_rules_cover_either_the_host_or_other_areas_not_both_unless_listed()
    {
        var rules = api.Services.GetRequiredService<OldHostIngressRules>().Rules;
        var all = AllAreas.SelectMany(Snapshot).ToList();
        var mixed = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var rule in rules)
        {
            var prefix = Segments(rule.PathPrefix)[1..];
            var host = all.Count(e => e.Area == rule.Area && Under(e.Template, prefix));
            var others = all.Where(e => e.Area != rule.Area && Under(e.Template, prefix)).Select(e => e.Area).Distinct().Order().ToList();
            if (host > 0 && others.Count > 0)
            {
                mixed.Add($"{rule.Area} {rule.PathPrefix}: {host}, {string.Join(", ", others)}");
            }
        }

        mixed.Should().BeEquivalentTo(MixedRules);
    }

    /// <summary>The area the old ingress's backend served <c>/api&lt;rest&gt;</c> from: os first, then the one other area.</summary>
    private static string? Owner(LegacyOsRouteResolver resolver, string method, string rest, string host)
    {
        var serving = AllAreas.Where(a => a != host && resolver.AreaServes(a, method, rest)).ToList();
        return serving.Contains(Areas.Os) ? Areas.Os
            : serving.Count == 1 ? serving[0]
            : serving.Count == 2 && serving.Contains(Areas.Logic) ? serving.Single(a => a != Areas.Logic)
            : null;
    }

    /// <summary>Whether the area has an endpoint at <c>/api/&lt;area&gt;&lt;rest&gt;</c> for any method.</summary>
    private static bool HostServes(LegacyOsRouteResolver resolver, string area, string rest) =>
        resolver.AreaServes(area, method: null, rest);

    private static bool Under(string template, string[] prefix)
    {
        var segments = Segments(template);
        return segments.Length >= prefix.Length + 1 && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase)
            && segments.AsSpan(1, prefix.Length).SequenceEqual(prefix);
    }

    private static string[] Segments(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries);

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
