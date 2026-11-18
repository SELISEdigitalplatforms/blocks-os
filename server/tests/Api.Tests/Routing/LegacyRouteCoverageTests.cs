using System.Text.Json;
using System.Text.RegularExpressions;
using Api.Tests.Parity;
using Blocks.Hosting.Routing;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Routing;

/// <summary>
/// Every legacy <c>/api/&lt;route&gt;</c> of the merged areas, from the real cut-off snapshots: when os does not serve it
/// and exactly one area does, the Api's legacy rewrite sends it to that area, for that HTTP method only. Routes that more
/// than one area serves, or that an os route shadows (they stay on os, so the old hosts need their per-host alias), are
/// listed explicitly, so a new overlap shows up here and in docs/devops-handoff.md. Routes several areas serve are
/// either resolved by the resolver's rules (the area the path names; logic yields to the area whose services its copy
/// wraps) or ambiguous (left on os).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class LegacyRouteCoverageTests(ApiFactory api)
{
    private static readonly string[] Methods = ["GET", "POST", "PUT", "DELETE", "PATCH"];

    private static readonly string[] NonOsAreas = [Areas.Data, Areas.Localization, Areas.Monitor, Areas.Logic];

    /// <summary>
    /// Legacy routes several non-os areas serve that the resolver's rules settle ("METHOD /template: areas -> winner").
    /// logic's <c>MonitorController</c> has monitor's eight read routes at the same path (the path names monitor: monitor
    /// wins); logic's <c>Health</c> and <c>Language</c> controllers wrap monitor's and localization's services through the
    /// in-process drivers (logic yields). Old logic-host callers reach logic's copies through the logic host's alias.
    /// </summary>
    public static readonly string[] ResolvedByRule =
    [
        "DELETE /api/Health/DeleteHealth: logic, monitor -> monitor",
        "GET /api/Health/Ping/<itemId>: logic, monitor -> monitor",
        "GET /api/Language/Gets: logic, localization -> localization",
        "GET /api/Monitor/GetIncidentList: logic, monitor -> monitor",
        "GET /api/Monitor/GetMonitorById: logic, monitor -> monitor",
        "GET /api/Monitor/GetMonitorDetails: logic, monitor -> monitor",
        "GET /api/Monitor/GetMonitorDownTime: logic, monitor -> monitor",
        "GET /api/Monitor/GetMonitorList: logic, monitor -> monitor",
        "GET /api/Monitor/GetMonitorListByRepoId: logic, monitor -> monitor",
        "GET /api/Monitor/GetMonitorResponseTime: logic, monitor -> monitor",
        "GET /api/Monitor/IsExternalServiceConfigured: logic, monitor -> monitor",
        "POST /api/Health/SaveHealth: logic, monitor -> monitor",
        "POST /api/Health/UpdateHealth: logic, monitor -> monitor",
    ];

    /// <summary>
    /// Legacy routes of these areas that more than one non-os area serves for the same method and no rule settles
    /// ("METHOD /template: areas"). The rewrite leaves them on os; callers reach them through the old host's per-host
    /// alias or the area prefix.
    /// </summary>
    public static readonly string[] Ambiguous = [];

    /// <summary>
    /// Legacy routes of these areas that an os endpoint also serves: the rewrite keeps them on os. All are logic's copies
    /// of os reads (logic's Identifier and CloudConfiguration were os's code); on the old os host these paths were os's,
    /// and the old logic host reaches logic's copy through its alias (<c>/api/logic/...</c>).
    /// </summary>
    public static readonly string[] ShadowedByOs =
    [
        "GET /api/Mail/GetMailBoxMail: os, logic",
        "GET /api/Mail/GetMailBoxMails: os, logic",
        "GET /api/Mail/Gets: os, logic",
        "GET /api/Notification/Get: os, logic",
        "GET /api/Notification/Gets: os, logic",
        "GET /api/Project/Get: os, logic",
        "GET /api/Project/Gets: os, logic",
        "POST /api/Certificate/UploadCertificate: os, logic",
        "POST /api/People/Gets: os, logic",
        "POST /api/Service/GetAll: os, logic",
    ];

    [Theory]
    [InlineData(Areas.Data)]
    [InlineData(Areas.Localization)]
    [InlineData(Areas.Monitor)]
    [InlineData(Areas.Logic)]
    public void A_legacy_route_served_by_one_area_only_goes_to_that_area_for_its_method(string area)
    {
        var resolver = api.Services.GetRequiredService<LegacyOsRouteResolver>();
        var legacy = Legacy(area);
        legacy.Should().NotBeEmpty();

        var wrong = new List<string>();
        var notServed = new List<string>();
        var checkedRoutes = 0;
        var listed = 0;
        foreach (var entry in legacy)
        {
            var path = SamplePath(resolver, entry);
            var serving = resolver.AreasServing(entry.Method, path);
            if (serving.Count == 0)
            {
                notServed.Add($"{entry.Method} {path}");
                continue;
            }

            if (serving.Contains(Areas.Os) || serving.Count(a => a != Areas.Os) != 1)
            {
                serving.Should().Contain(area, $"{entry.Method} {path} is {area}'s");
                listed++; // checked against the lists below
                continue;
            }

            serving.Should().Equal([area], $"{entry.Method} {path} is {area}'s");
            checkedRoutes++;
            var resolved = resolver.ResolveArea(entry.Method, path);
            if (resolved != area)
            {
                wrong.Add($"{entry.Method} {path} -> {resolved}");
            }

            // The method matters: a method no area serves at this path does not go to this area.
            foreach (var other in Methods.Where(m => resolver.AreasServing(m, path).Count == 0))
            {
                if (resolver.ResolveArea(other, path) == area)
                {
                    wrong.Add($"{other} {path} -> {area} (only {entry.Method} is served)");
                }
            }
        }

        string.Join("; ", notServed).Should().BeEmpty("every legacy route of the snapshot is an endpoint of the merged Api");
        string.Join("; ", wrong).Should().BeEmpty();
        (checkedRoutes + listed).Should().Be(legacy.Count);
        checkedRoutes.Should().BeGreaterThan(0);
    }

    [Fact]
    public void Routes_more_than_one_area_serves_are_the_listed_ones()
    {
        var resolver = api.Services.GetRequiredService<LegacyOsRouteResolver>();
        var resolvedByRule = new SortedSet<string>(StringComparer.Ordinal);
        var ambiguous = new SortedSet<string>(StringComparer.Ordinal);
        var shadowed = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var entry in NonOsAreas.SelectMany(Legacy))
        {
            var path = SamplePath(resolver, entry);
            var template = entry.Template.Replace('{', '<').Replace('}', '>'); // as listed (no braces in assertion text)
            var serving = resolver.AreasServing(entry.Method, path);
            var others = serving.Where(a => a != Areas.Os).ToList();
            var resolved = resolver.ResolveArea(entry.Method, path);
            if (serving.Contains(Areas.Os))
            {
                shadowed.Add($"{entry.Method} /{template}: os, {string.Join(", ", others)}");
                resolved.Should().Be(Areas.Os);
            }
            else if (others.Count > 1)
            {
                if (resolved is null || resolved == Areas.Os)
                {
                    ambiguous.Add($"{entry.Method} /{template}: {string.Join(", ", others)}");
                }
                else
                {
                    others.Should().Contain(resolved);
                    resolvedByRule.Add($"{entry.Method} /{template}: {string.Join(", ", others)} -> {resolved}");
                }
            }
        }

        Difference(resolvedByRule, ResolvedByRule).Should().BeEmpty("routes resolved by a rule are the listed ones");
        Difference(ambiguous, Ambiguous).Should().BeEmpty("ambiguous routes are the listed ones");
        Difference(shadowed, ShadowedByOs).Should().BeEmpty("routes os shadows are the listed ones");
    }

    private static string Difference(IReadOnlyCollection<string> actual, IReadOnlyCollection<string> listed)
    {
        var unlisted = actual.Except(listed, StringComparer.Ordinal).Select(e => "unlisted: " + e);
        var gone = listed.Except(actual, StringComparer.Ordinal).Select(e => "listed but not found: " + e);
        return string.Join(Environment.NewLine, unlisted.Concat(gone));
    }

    private static List<EndpointParityTests.SnapshotEntry> Legacy(string area)
    {
        var json = File.ReadAllText(RepoPaths.Output("Parity", "snapshot", area + ".json"));
        var snapshot = JsonSerializer.Deserialize<List<EndpointParityTests.SnapshotEntry>>(
            json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        return [.. snapshot.Where(e => e.Template.StartsWith("api/", StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>
    /// A concrete path for the template: each parameter becomes <c>42</c>, or <c>x42</c> when no area serves the numeric
    /// form (data's entity and schema names must start with a letter); a catch-all also gets a second segment.
    /// </summary>
    private static string SamplePath(LegacyOsRouteResolver resolver, EndpointParityTests.SnapshotEntry entry)
    {
        var numeric = "/" + Regex.Replace(entry.Template, "{[^}]*}", "42");
        return resolver.AreasServing(entry.Method, numeric).Count > 0
            ? numeric
            : "/" + Regex.Replace(entry.Template, "{[^}]*}", "x42");
    }
}
