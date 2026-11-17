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
/// listed explicitly, so a new overlap shows up here and in docs/devops-handoff.md.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class LegacyRouteCoverageTests(ApiFactory api)
{
    private static readonly string[] Methods = ["GET", "POST", "PUT", "DELETE", "PATCH"];

    /// <summary>
    /// Legacy routes of these areas that more than one non-os area serves for the same method ("METHOD /template: areas").
    /// The rewrite leaves them on os; callers reach them through the old host's per-host alias or the area prefix.
    /// </summary>
    public static readonly string[] Ambiguous = [];

    /// <summary>Legacy routes of these areas that an os endpoint also serves: the rewrite keeps them on os.</summary>
    public static readonly string[] ShadowedByOs = [];

    [Theory]
    [InlineData(Areas.Data)]
    [InlineData(Areas.Localization)]
    [InlineData(Areas.Monitor)]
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
        var ambiguous = new SortedSet<string>(StringComparer.Ordinal);
        var shadowed = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var entry in new[] { Areas.Data, Areas.Localization, Areas.Monitor }.SelectMany(Legacy))
        {
            var path = SamplePath(resolver, entry);
            var serving = resolver.AreasServing(entry.Method, path);
            var others = serving.Where(a => a != Areas.Os).ToList();
            if (serving.Contains(Areas.Os))
            {
                shadowed.Add($"{entry.Method} /{entry.Template}: os, {string.Join(", ", others)}");
                resolver.ResolveArea(entry.Method, path).Should().Be(Areas.Os);
            }
            else if (others.Count > 1)
            {
                ambiguous.Add($"{entry.Method} /{entry.Template}: {string.Join(", ", others)}");
                resolver.ResolveArea(entry.Method, path).Should().Be(Areas.Os, "an ambiguous legacy path stays on os");
            }
        }

        string.Join("; ", ambiguous).Should().Be(string.Join("; ", Ambiguous));
        string.Join("; ", shadowed).Should().Be(string.Join("; ", ShadowedByOs));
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
    /// form (data's entity and schema names must start with a letter).
    /// </summary>
    private static string SamplePath(LegacyOsRouteResolver resolver, EndpointParityTests.SnapshotEntry entry)
    {
        var numeric = "/" + Regex.Replace(entry.Template, "{[^}]*}", "42");
        return resolver.AreasServing(entry.Method, numeric).Count > 0
            ? numeric
            : "/" + Regex.Replace(entry.Template, "{[^}]*}", "x42");
    }
}
